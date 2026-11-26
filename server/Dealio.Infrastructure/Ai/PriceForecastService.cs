namespace Dealio.Infrastructure.Ai;

using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Dealio.Application.DTOs.Products;
using Dealio.Application.Interfaces.Services;
using Dealio.Infrastructure.Persistence;

public sealed class PriceForecastOptions
{
    // Container DNS name in Compose; localhost when the API runs on the host.
    public string BaseUrl { get; set; } = "http://localhost:8000";
    public int TimeoutMs { get; set; } = 2_500;
    public int HistoryDays { get; set; } = 180;

    // The model needs 14 daily-ish points; below that we answer without a
    // network call so the page never waits on a hopeless request.
    public int MinPoints { get; set; } = 14;
    public int MaxPoints { get; set; } = 180;
}

public sealed record ForecastObservation(DateTime RecordedAt, decimal Price, string CurrencyCode);

// Reads the stored history for one product, sends the best-covered listing
// to the Python forecasting service, and returns its answer unchanged. The
// one thing this class owns is the "which series is the product's price"
// decision, which is unit tested because getting it wrong would quietly
// forecast a different offer.
public sealed class PriceForecastService(
    ApplicationDbContext db,
    IHttpClientFactory httpClientFactory,
    IOptions<PriceForecastOptions> options,
    ILogger<PriceForecastService> logger) : IPriceForecastService
{
    private readonly PriceForecastOptions _options = options.Value;

    public async Task<PriceForecastResponse> GetAsync(
        Guid productId, CancellationToken cancellationToken = default)
    {
        var since = DateTime.UtcNow.AddDays(-Math.Clamp(_options.HistoryDays, 30, 730));

        var rows = await db.StoreProductListings.AsNoTracking()
            .Where(listing => listing.ProductId == productId && listing.IsActive)
            .Select(listing => listing.PriceHistories
                .Where(history => history.RecordedAt >= since)
                .OrderBy(history => history.RecordedAt)
                .Select(history => new { history.RecordedAt, history.Price, history.CurrencyCode })
                .ToList())
            .ToListAsync(cancellationToken);

        var series = rows
            .Select(list => (IReadOnlyList<ForecastObservation>)list
                .Select(point => new ForecastObservation(point.RecordedAt, point.Price, point.CurrencyCode))
                .ToList())
            .ToList();

        var best = SelectBestSeries(series);
        if (best.Count < _options.MinPoints)
        {
            return new PriceForecastResponse
            {
                Available = false,
                Reason = best.Count == 0
                    ? "No stored price history for this product yet."
                    : $"Not enough price history: {best.Count} points, {_options.MinPoints} needed.",
                Points = best.Count,
            };
        }

        var points = best
            .TakeLast(Math.Clamp(_options.MaxPoints, _options.MinPoints, 2_000))
            .Select(point => new PriceForecastPoint { Date = point.RecordedAt, Price = point.Price })
            .ToList();
        var currency = best[^1].CurrencyCode;

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var client = httpClientFactory.CreateClient("price-forecast");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(_options.TimeoutMs, 200, 10_000)));

            using var response = await client.PostAsJsonAsync(
                $"{_options.BaseUrl.TrimEnd('/')}/predict",
                new { productId, currency, history = points },
                timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "ai_call kind=price_forecast product={ProductId} status=http_{Status} latency_ms={Latency}",
                    productId, (int)response.StatusCode, stopwatch.ElapsedMilliseconds);
                return Unavailable("Forecast service returned an error.", points.Count, stopwatch);
            }

            var forecast = await response.Content.ReadFromJsonAsync<PriceForecastResponse>(
                new JsonSerializerOptions(JsonSerializerDefaults.Web), timeout.Token);

            stopwatch.Stop();
            if (forecast is null)
                return Unavailable("Forecast service returned an empty response.", points.Count, stopwatch);

            forecast.Currency ??= currency;
            forecast.LatencyMs = stopwatch.ElapsedMilliseconds;
            if (forecast.Available)
            {
                if (forecast.DropProbability is not { } probability
                    || !double.IsFinite(probability)
                    || probability is < 0 or > 1)
                {
                    return Unavailable("Forecast service returned an invalid probability.", points.Count, stopwatch);
                }

                if (forecast.Recommendation is not ("wait" or "buy"))
                    forecast.Recommendation = probability >= 0.5 ? "wait" : "buy";
            }

            logger.LogInformation(
                "ai_call kind=price_forecast product={ProductId} model={Model} points={Points} probability={Probability} recommendation={Recommendation} latency_ms={Latency} status=ok",
                productId, forecast.Model, points.Count, forecast.DropProbability,
                forecast.Recommendation, forecast.LatencyMs);
            return forecast;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException or JsonException)
        {
            stopwatch.Stop();
            logger.LogWarning(
                "ai_call kind=price_forecast product={ProductId} points={Points} latency_ms={Latency} status={Status}",
                productId, points.Count, stopwatch.ElapsedMilliseconds,
                ex is TaskCanceledException ? "timeout" : "unavailable");
            return Unavailable("Forecast service is unavailable.", points.Count, stopwatch);
        }
    }

    // Most observations wins; ties go to the series with the freshest point.
    // A listing with one old scrape should never beat one with 40 recent
    // points just because it happens to be first in the table.
    public static IReadOnlyList<ForecastObservation> SelectBestSeries(
        IEnumerable<IReadOnlyList<ForecastObservation>> series)
    {
        IReadOnlyList<ForecastObservation> best = [];
        foreach (var candidate in series)
        {
            if (candidate.Count == 0) continue;
            if (candidate.Count > best.Count
                || (candidate.Count == best.Count && best.Count > 0
                    && candidate[^1].RecordedAt > best[^1].RecordedAt))
            {
                best = candidate;
            }
        }

        return best
            .GroupBy(point => point.RecordedAt)
            .Select(group => group.Last())
            .OrderBy(point => point.RecordedAt)
            .ToList();
    }

    private static PriceForecastResponse Unavailable(
        string reason, int points, Stopwatch stopwatch) => new()
    {
        Available = false,
        Reason = reason,
        Points = points,
        LatencyMs = stopwatch.ElapsedMilliseconds,
    };
}
