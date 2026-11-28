namespace Dealio.Infrastructure.Images;

using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Dealio.Application.Interfaces.Services;
using Dealio.Application.Scrapers;
using Dealio.Infrastructure.Persistence;

public sealed class ProductImageResolver(
    IHttpClientFactory httpClientFactory,
    ApplicationDbContext db,
    IMemoryCache localCache,
    ICacheService? sharedCache = null,
    ILogger<ProductImageResolver>? logger = null) : IProductImageResolver
{
    private const int HeadByteBudget = 384 * 1024;
    private static readonly TimeSpan PositiveCacheLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan NegativeCacheLifetime = TimeSpan.FromHours(2);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(4);

    public async Task<string?> ResolveForProductAsync(Guid productId, CancellationToken ct = default)
    {
        var cacheKey = $"img-resolve:p:{productId:N}";
        var cached = await GetCachedUrlAsync(cacheKey, ct);
        if (cached is not null) return cached.Length == 0 ? null : cached;

        var storedImage = await db.ProductImages.AsNoTracking()
            .Where(img => img.ProductId == productId && !string.IsNullOrWhiteSpace(img.Url))
            .OrderByDescending(img => img.IsPrimary)
            .Select(img => img.Url)
            .FirstOrDefaultAsync(ct);

        if (!string.IsNullOrWhiteSpace(storedImage)
            && Uri.TryCreate(storedImage, UriKind.Absolute, out var storedUri)
            && storedUri.Scheme == Uri.UriSchemeHttps
            && IsResolvablePublicHost(storedUri))
        {
            localCache.Set(cacheKey, storedImage, PositiveCacheLifetime);
            if (sharedCache is not null) await sharedCache.SetAsync(cacheKey, storedImage, PositiveCacheLifetime, ct);
            return storedImage;
        }

        var listingUrl = await db.StoreProductListings.AsNoTracking()
            .Where(listing => listing.ProductId == productId && listing.IsActive)
            .OrderByDescending(listing => listing.LastScrapedAt)
            .Select(listing => listing.ProductUrl)
            .FirstOrDefaultAsync(ct);

        string? resolved = null;
        if (!string.IsNullOrWhiteSpace(listingUrl)
            && Uri.TryCreate(listingUrl, UriKind.Absolute, out var pageUrl)
            && pageUrl.Scheme == Uri.UriSchemeHttps
            && IsResolvablePublicHost(pageUrl)
            && ScraperHelpers.IsProductDetailUrl(listingUrl))
            resolved = await FetchAndMineAsync(pageUrl);

        if (resolved is not null)
        {
            if (string.IsNullOrWhiteSpace(storedImage))
            {
                try
                {
                    db.ProductImages.Add(new Domain.Entities.ProductImage
                    {
                        ProductId = productId,
                        Url = resolved,
                        IsPrimary = true,
                    });
                    await db.SaveChangesAsync(ct);
                }
                catch (Exception ex)
                {
                    logger?.LogDebug(ex, "Could not persist resolved image for product {ProductId}.", productId);
                }
            }
            localCache.Set(cacheKey, resolved, PositiveCacheLifetime);
            if (sharedCache is not null) await sharedCache.SetAsync(cacheKey, resolved, PositiveCacheLifetime, ct);
            return resolved;
        }

        localCache.Set(cacheKey, string.Empty, NegativeCacheLifetime);
        if (sharedCache is not null) await sharedCache.SetAsync(cacheKey, string.Empty, NegativeCacheLifetime, ct);
        return null;
    }

    public async Task<string?> ResolveForUrlAsync(Uri pageUrl, CancellationToken ct = default)
    {
        if (pageUrl.Scheme != Uri.UriSchemeHttps
            || !IsResolvablePublicHost(pageUrl)
            || !ScraperHelpers.IsProductDetailUrl(pageUrl.ToString()))
            return null;

        var cacheKey = $"img-resolve:u:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pageUrl.ToString()))).ToLowerInvariant()}";
        var cached = await GetCachedUrlAsync(cacheKey, ct);
        if (cached is not null) return cached.Length == 0 ? null : cached;

        var resolved = await FetchAndMineAsync(pageUrl);
        if (resolved is not null)
        {
            localCache.Set(cacheKey, resolved, PositiveCacheLifetime);
            if (sharedCache is not null) await sharedCache.SetAsync(cacheKey, resolved, PositiveCacheLifetime, ct);
            return resolved;
        }

        localCache.Set(cacheKey, string.Empty, NegativeCacheLifetime);
        if (sharedCache is not null) await sharedCache.SetAsync(cacheKey, string.Empty, NegativeCacheLifetime, ct);
        return null;
    }

    private async Task<string?> GetCachedUrlAsync(string cacheKey, CancellationToken ct)
    {
        if (localCache.TryGetValue(cacheKey, out string? local)) return local;
        if (sharedCache is null) return null;
        try
        {
            return await sharedCache.GetAsync<string>(cacheKey, ct);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Image-resolve shared cache read failed; falling back to a live fetch.");
            return null;
        }
    }

    private async Task<string?> FetchAndMineAsync(Uri pageUrl)
    {
        var client = httpClientFactory.CreateClient("product-search");
        string? image = null;
        Exception? failure = null;
        try
        {
            using var response = await SendFollowingRedirectsAsync(client, pageUrl);
            if (response is null)
            {
                logger?.LogDebug("Image resolve stopped on a non-https redirect for {Url}.", pageUrl);
            }
            else if (!response.IsSuccessStatusCode)
            {
                logger?.LogDebug("Image resolve fetch for {Url} returned {Status}.", pageUrl, (int)response.StatusCode);
            }
            else
            {
                var head = await ReadHeadAsync(response.Content);
                image = ProductPageImageMiner.Mine(head, response.RequestMessage?.RequestUri ?? pageUrl);
                if (image is null)
                    logger?.LogDebug("Image resolve mined no photo from {Length} bytes of {Url}.", head.Length, pageUrl);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            failure = ex;
        }
        if (image is null && failure is not null)
            logger?.LogDebug(failure, "Image resolve fetch failed for {Url}.", pageUrl);
        return image;
    }

    private static bool IsResolvablePublicHost(Uri uri)
    {
        var host = uri.Host;
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".example", StringComparison.OrdinalIgnoreCase))
            return false;
        if (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip))
            return false;
        return true;
    }

    private static async Task<HttpResponseMessage?> SendFollowingRedirectsAsync(HttpClient client, Uri pageUrl)
    {
        using var timeout = new CancellationTokenSource(FetchTimeout);
        var current = pageUrl;
        for (var redirect = 0; redirect <= 3; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", ScraperHelpers.RandomUserAgent());
            request.Headers.Add("Accept-Language", "en-US,en;q=0.9");
            request.Headers.Add("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            request.Headers.Add("Referer", current.GetLeftPart(UriPartial.Authority));
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!IsRedirect(response.StatusCode) || response.Headers.Location is not { } location)
                return response;
            response.Dispose();

            var next = location.IsAbsoluteUri ? location : new Uri(current, location);
            if (next.Scheme != Uri.UriSchemeHttps) return null;
            current = new UriBuilder(next) { Scheme = Uri.UriSchemeHttps, Port = 443 }.Uri;
        }
        return null;
    }

    private static bool IsRedirect(HttpStatusCode status)
        => status is HttpStatusCode.MultipleChoices or HttpStatusCode.MovedPermanently or HttpStatusCode.Found
            or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static async Task<string> ReadHeadAsync(HttpContent content)
    {
        await using var stream = await content.ReadAsStreamAsync();
        var buffer = new byte[HeadByteBudget];
        var read = 0;
        while (read < HeadByteBudget)
        {
            var chunk = await stream.ReadAsync(buffer.AsMemory(read, HeadByteBudget - read));
            if (chunk == 0) break;
            read += chunk;
        }
        return Encoding.UTF8.GetString(buffer, 0, read);
    }
}
