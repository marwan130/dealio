namespace Dealio.Infrastructure.Ai;

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pgvector;
using Pgvector.EntityFrameworkCore;
using Dealio.Application.Ai;
using Dealio.Application.DTOs.Products;
using Dealio.Application.Interfaces.Services;
using Dealio.Domain.Markets;
using Dealio.Infrastructure.Persistence;

public sealed class NaturalSearchOptions
{
    // Below this cosine similarity a neighbour is treated as unrelated. Tuned
    // against eval/search/queries.jsonl; see the README table.
    public double MinSimilarity { get; set; } = 0.55;

    // Query embeddings are deterministic, so caching them is always safe.
    public int EmbeddingCacheHours { get; set; } = 168;

    // Upper bound on HNSW neighbours pulled before filtering. Keeps the query
    // bounded regardless of catalog size.
    public int MaxCandidates { get; set; } = 200;
}

public sealed class NaturalSearchService(
    ApplicationDbContext db,
    INaturalQueryParser queryParser,
    IEmbeddingService embeddings,
    IOptions<NaturalSearchOptions> options,
    ICacheService? cache,
    ILogger<NaturalSearchService> logger) : INaturalSearchService
{
    private readonly NaturalSearchOptions _options = options.Value;

    public async Task<NaturalSearchResponse?> SearchAsync(
        NaturalSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = (request.Query ?? string.Empty).Trim();
        if (query.Length is < 2 or > 300) return null;

        var total = Stopwatch.StartNew();
        var limit = Math.Clamp(request.Limit <= 0 ? 24 : request.Limit, 1, 50);

        var parsed = await queryParser.ParseAsync(query, cancellationToken);
        var filters = parsed.Filters;
        if (!string.IsNullOrWhiteSpace(request.Brand)) filters = filters with { Brand = request.Brand.Trim() };
        if (request.MinPrice.HasValue) filters = filters with { MinPrice = Math.Max(0, request.MinPrice.Value) };
        if (request.MaxPrice.HasValue) filters = filters with { MaxPrice = Math.Max(0, request.MaxPrice.Value) };

        // The catalog is shared across markets; when the UI has a market
        // selected, keep the fast path consistent with the live feed instead
        // of returning products the client would immediately filter out.
        var market = MiddleEastMarkets.Find(request.Market);

        var categoryId = request.CategoryId;
        var categoryName = filters.Category;
        if (categoryId is null && categoryName is not null)
        {
            categoryId = await db.Categories.AsNoTracking()
                .Where(c => EF.Functions.ILike(c.Name, categoryName))
                .Select(c => (long?)c.CategoryId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var (vector, embeddingCached, embeddingMs) =
            await QueryVectorAsync(filters.KeyPhrase, cancellationToken);

        var retrieval = Stopwatch.StartNew();
        List<RankedProduct> ranked;
        string source;
        var relaxed = false;
        if (vector is not null)
        {
            ranked = await VectorSearchAsync(vector, filters, categoryId, market, limit, cancellationToken);
            source = "vector";

            // The LLM occasionally adds a plausible but wrong hard filter
            // ("power bank" -> Mobile Phones). When that hides every result,
            // retry on similarity alone; prices and explicit UI filters stay,
            // because silently exceeding a stated budget is worse than an
            // empty grid.
            var hasSoftFilters = filters.Brand is not null || categoryId is not null
                                 || filters.Storage is not null || filters.Color is not null
                                 || filters.Condition is not null;
            if (ranked.Count == 0 && hasSoftFilters)
            {
                var relaxedFilters = filters with
                {
                    Brand = string.IsNullOrWhiteSpace(request.Brand) ? null : request.Brand.Trim(),
                    Category = null,
                    Storage = null,
                    Color = null,
                    Condition = null,
                };
                ranked = await VectorSearchAsync(
                    vector, relaxedFilters, request.CategoryId, market, limit, cancellationToken);
                relaxed = ranked.Count > 0;
            }
        }
        else
        {
            ranked = await KeywordSearchAsync(filters, categoryId, market, limit, cancellationToken);
            source = "keyword";
        }

        var summaries = await HydrateAsync(ranked, market, cancellationToken);
        retrieval.Stop();

        var ordered = Sort(summaries, request.SortBy);
        total.Stop();

        logger.LogInformation(
            "natural_search chars={Chars} parser={Parser} source={Source} relaxed={Relaxed} filters_brand={Brand} filters_category={Category} min={Min} max={Max} candidates={Candidates} returned={Returned} embedding_cached={EmbeddingCached} embedding_ms={EmbeddingMs} retrieval_ms={RetrievalMs} took_ms={TookMs}",
            query.Length, parsed.Parser, source, relaxed,
            filters.Brand ?? "-", filters.Category ?? "-", filters.MinPrice, filters.MaxPrice,
            ranked.Count, ordered.Count, embeddingCached, embeddingMs,
            retrieval.ElapsedMilliseconds, total.ElapsedMilliseconds);

        return new NaturalSearchResponse
        {
            Query = query,
            Source = source,
            Parser = parsed.Parser,
            Filters = filters,
            Content = ordered,
            TotalElements = ranked.Count,
            TookMs = total.ElapsedMilliseconds,
            EmbeddingCached = embeddingCached,
            EmbeddingMs = embeddingMs,
            RetrievalMs = retrieval.ElapsedMilliseconds,
            ParseMs = parsed.LatencyMs,
            Relaxed = relaxed,
        };
    }

    private async Task<(float[]? Vector, bool Cached, long Ms)> QueryVectorAsync(
        string text, CancellationToken ct)
    {
        if (!embeddings.IsConfigured || string.IsNullOrWhiteSpace(text)) return (null, false, 0);

        var key = EmbeddingKey(text);
        if (cache is not null)
        {
            var cached = await cache.GetAsync<float[]>(key, ct);
            if (cached is { Length: > 0 }) return (cached, true, 0);
        }

        var stopwatch = Stopwatch.StartNew();
        var vector = await embeddings.EmbedAsync(text, ct);
        stopwatch.Stop();

        if (vector is { Length: > 0 } && cache is not null)
            await cache.SetAsync(
                key,
                vector,
                TimeSpan.FromHours(Math.Clamp(_options.EmbeddingCacheHours, 1, 24 * 30)),
                ct);

        return (vector, false, stopwatch.ElapsedMilliseconds);
    }

    private async Task<List<RankedProduct>> VectorSearchAsync(
        float[] values,
        NaturalQueryFilters filters,
        long? categoryId,
        MarketInfo? market,
        int limit,
        CancellationToken ct)
    {
        var vector = new Vector(values);
        var fetch = Math.Clamp(limit * 5, 50, Math.Clamp(_options.MaxCandidates, 50, 1000));

        var query = from embedding in db.ProductEmbeddings.AsNoTracking()
                    join product in db.Products.AsNoTracking()
                        on embedding.ProductId equals product.ProductId
                    where embedding.Model == embeddings.Model
                    select new { embedding, product };

        if (!string.IsNullOrWhiteSpace(filters.Brand))
        {
            var brand = filters.Brand;
            query = query.Where(x =>
                EF.Functions.ILike(x.product.Brand!, brand)
                || db.ProductAttributes.Any(a => a.ProductId == x.product.ProductId
                                                 && EF.Functions.ILike(a.Brand!, brand)));
        }

        if (categoryId.HasValue)
        {
            var id = categoryId.Value;
            query = query.Where(x => x.product.CategoryId == id);
        }

        var scoped = market is not null;
        var country = market?.Country ?? string.Empty;
        var code = market?.Code ?? string.Empty;
        if (scoped)
        {
            // Stores created by the import path use the country name; the
            // eval seed and older rows sometimes store the market code.
            query = query.Where(x => x.product.Listings.Any(l => l.IsActive
                && (l.Store.Country == country || l.Store.Country == code)));
        }

        if (!string.IsNullOrWhiteSpace(filters.Storage))
        {
            // "256 GB" and "256GB" describe the same capacity.
            var storage = filters.Storage.Replace(" ", string.Empty);
            query = query.Where(x => db.ProductAttributes.Any(a =>
                a.ProductId == x.product.ProductId
                && a.Storage != null
                && EF.Functions.ILike(a.Storage.Replace(" ", string.Empty), storage)));
        }

        if (!string.IsNullOrWhiteSpace(filters.Color))
        {
            var color = filters.Color;
            query = query.Where(x =>
                db.ProductAttributes.Any(a => a.ProductId == x.product.ProductId
                                              && a.Color != null
                                              && EF.Functions.ILike(a.Color, color))
                || EF.Functions.ILike(x.product.Name, $"%{color}%"));
        }

        if (!string.IsNullOrWhiteSpace(filters.Condition))
        {
            var condition = filters.Condition;
            query = query.Where(x => db.ProductAttributes.Any(a =>
                a.ProductId == x.product.ProductId
                && a.Condition != null
                && EF.Functions.ILike(a.Condition, condition)));
        }

        if (filters.MinPrice.HasValue)
        {
            var min = filters.MinPrice.Value;
            query = query.Where(x => x.product.Listings.Any(l => l.IsActive
                    && (!scoped || l.Store.Country == country || l.Store.Country == code))
                && !x.product.Listings.Any(l => l.IsActive
                    && (!scoped || l.Store.Country == country || l.Store.Country == code)
                    && l.PriceHistories.OrderByDescending(h => h.RecordedAt)
                        .Select(h => (decimal?)h.Price).FirstOrDefault() < min));
        }

        if (filters.MaxPrice.HasValue)
        {
            var max = filters.MaxPrice.Value;
            query = query.Where(x => x.product.Listings.Any(l => l.IsActive
                && (!scoped || l.Store.Country == country || l.Store.Country == code)
                && l.PriceHistories.OrderByDescending(h => h.RecordedAt)
                    .Select(h => (decimal?)h.Price).FirstOrDefault() <= max));
        }

        var candidates = await query
            .OrderBy(x => x.embedding.Embedding.CosineDistance(vector))
            .Take(fetch)
            .Select(x => new
            {
                x.product.ProductId,
                Distance = x.embedding.Embedding.CosineDistance(vector),
            })
            .ToListAsync(ct);

        var floor = Math.Clamp(_options.MinSimilarity, -1, 0.999);
        return candidates
            .Select(c => new RankedProduct(c.ProductId, 1 - c.Distance))
            .Where(c => c.Similarity >= floor)
            .ToList();
    }

    // Text fallback for when the embedding provider is unavailable. It keeps
    // search usable (and the UI honest, via Source=keyword) instead of
    // returning an empty grid.
    private async Task<List<RankedProduct>> KeywordSearchAsync(
        NaturalQueryFilters filters,
        long? categoryId,
        MarketInfo? market,
        int limit,
        CancellationToken ct)
    {
        var tokens = (filters.KeyPhrase ?? string.Empty)
            .ToLowerInvariant()
            .Split([' ', ',', '-', '/', '|'], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 3)
            .Distinct()
            .ToArray();
        if (tokens.Length == 0) return [];

        var anchor = tokens.OrderByDescending(t => t.Length).First();
        var query = db.Products.AsNoTracking()
            .Where(p => EF.Functions.ILike(p.Name, $"%{anchor}%"));

        if (categoryId.HasValue)
        {
            var id = categoryId.Value;
            query = query.Where(p => p.CategoryId == id);
        }

        var scoped = market is not null;
        var country = market?.Country ?? string.Empty;
        var code = market?.Code ?? string.Empty;
        if (scoped)
        {
            query = query.Where(p => p.Listings.Any(l => l.IsActive
                && (l.Store.Country == country || l.Store.Country == code)));
        }

        if (!string.IsNullOrWhiteSpace(filters.Brand))
        {
            var brand = filters.Brand;
            query = query.Where(p => EF.Functions.ILike(p.Brand!, brand)
                                     || db.ProductAttributes.Any(a => a.ProductId == p.ProductId
                                                                      && EF.Functions.ILike(a.Brand!, brand)));
        }

        if (!string.IsNullOrWhiteSpace(filters.Storage))
        {
            var storage = filters.Storage.Replace(" ", string.Empty);
            query = query.Where(p => db.ProductAttributes.Any(a =>
                a.ProductId == p.ProductId
                && a.Storage != null
                && EF.Functions.ILike(a.Storage.Replace(" ", string.Empty), storage)));
        }

        if (!string.IsNullOrWhiteSpace(filters.Color))
        {
            var color = filters.Color;
            query = query.Where(p =>
                db.ProductAttributes.Any(a => a.ProductId == p.ProductId
                                              && a.Color != null
                                              && EF.Functions.ILike(a.Color, color))
                || EF.Functions.ILike(p.Name, $"%{color}%"));
        }

        if (!string.IsNullOrWhiteSpace(filters.Condition))
        {
            var condition = filters.Condition;
            query = query.Where(p => db.ProductAttributes.Any(a =>
                a.ProductId == p.ProductId
                && a.Condition != null
                && EF.Functions.ILike(a.Condition, condition)));
        }

        if (filters.MinPrice.HasValue)
        {
            var min = filters.MinPrice.Value;
            query = query.Where(p => p.Listings.Any(l => l.IsActive
                    && (!scoped || l.Store.Country == country || l.Store.Country == code))
                && !p.Listings.Any(l => l.IsActive
                    && (!scoped || l.Store.Country == country || l.Store.Country == code)
                    && l.PriceHistories.OrderByDescending(h => h.RecordedAt)
                        .Select(h => (decimal?)h.Price).FirstOrDefault() < min));
        }

        if (filters.MaxPrice.HasValue)
        {
            var max = filters.MaxPrice.Value;
            query = query.Where(p => p.Listings.Any(l => l.IsActive
                && (!scoped || l.Store.Country == country || l.Store.Country == code)
                && l.PriceHistories.OrderByDescending(h => h.RecordedAt)
                    .Select(h => (decimal?)h.Price).FirstOrDefault() <= max));
        }

        var rows = await query
            .OrderBy(p => p.Name)
            .Take(Math.Clamp(limit * 4, 40, 200))
            .Select(p => new { p.ProductId, p.Name })
            .ToListAsync(ct);

        return rows
            .Select(r =>
            {
                var lower = r.Name.ToLowerInvariant();
                var hits = tokens.Count(t => lower.Contains(t));
                return new RankedProduct(r.ProductId, hits / (double)tokens.Length);
            })
            .Where(r => r.Similarity > 0)
            .OrderByDescending(r => r.Similarity)
            .ToList();
    }

    private async Task<List<ProductSummaryResponse>> HydrateAsync(
        IReadOnlyList<RankedProduct> ranked, MarketInfo? market, CancellationToken ct)
    {
        if (ranked.Count == 0) return [];

        var ids = ranked.Select(r => r.ProductId).ToList();

        var products = await db.Products.AsNoTracking()
            .Where(p => ids.Contains(p.ProductId))
            .Select(p => new
            {
                p.ProductId,
                p.Name,
                p.Brand,
                Category = p.Category != null ? p.Category.Name : null,
                Image = p.Images.OrderByDescending(i => i.IsPrimary).Select(i => i.Url).FirstOrDefault(),
            })
            .ToListAsync(ct);

        // One row per active listing with only its latest observation, so the
        // price summary needs two round trips total instead of one query per
        // product (the N+1 the catalog feed used to have). A market-scoped
        // search also scopes the price and store count to that market.
        var scoped = market is not null;
        var country = market?.Country ?? string.Empty;
        var code = market?.Code ?? string.Empty;
        var listings = await db.StoreProductListings.AsNoTracking()
            .Where(l => ids.Contains(l.ProductId) && l.IsActive
                && (!scoped || l.Store.Country == country || l.Store.Country == code))
            .Select(l => new
            {
                l.ProductId,
                l.StoreId,
                Latest = l.PriceHistories
                    .OrderByDescending(h => h.RecordedAt)
                    .Select(h => new { h.Price, h.CurrencyCode })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        var listingsByProduct = listings
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var productsById = products.ToDictionary(p => p.ProductId);

        var summaries = new List<ProductSummaryResponse>(ranked.Count);
        foreach (var candidate in ranked)
        {
            if (!productsById.TryGetValue(candidate.ProductId, out var product)) continue;
            var productListings = listingsByProduct.GetValueOrDefault(candidate.ProductId) ?? [];
            var latest = productListings
                .Where(l => l.Latest is not null)
                .Select(l => l.Latest!)
                .ToList();
            var currencies = latest.Select(l => l.CurrencyCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var comparable = currencies.Count == 1 ? currencies[0] : null;
            var lowest = comparable is null ? (decimal?)null : latest.Min(l => l.Price);

            summaries.Add(new ProductSummaryResponse
            {
                ProductId = product.ProductId,
                Name = product.Name,
                Brand = product.Brand,
                Category = product.Category,
                PrimaryImage = product.Image,
                LowestPrice = lowest,
                Currency = comparable,
                CurrencyCode = comparable,
                StoreCount = productListings.Select(l => l.StoreId).Distinct().Count(),
            });
        }

        return summaries;
    }

    private static List<ProductSummaryResponse> Sort(
        IReadOnlyList<ProductSummaryResponse> summaries, string? sortBy)
    {
        // Relevance = the order the vector index returned; the list already
        // arrives ranked, so sorting is only applied when asked for.
        return sortBy switch
        {
            "price_asc" => summaries.OrderBy(s => s.LowestPrice ?? decimal.MaxValue).ToList(),
            "price_desc" => summaries.OrderByDescending(s => s.LowestPrice ?? decimal.MinValue).ToList(),
            "name" => summaries.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            "stores" or "store" => summaries.OrderByDescending(s => s.StoreCount).ToList(),
            _ => summaries.ToList(),
        };
    }

    private string EmbeddingKey(string text)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Trim().ToLowerInvariant())));
        return $"qemb:v1:{embeddings.Model}:{hash.ToLowerInvariant()}";
    }

    private sealed record RankedProduct(Guid ProductId, double Similarity);
}
