namespace Dealio.Infrastructure.Ai;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Dealio.Application.Ai;
using Dealio.Application.Interfaces.Services;

public sealed class QueryUnderstandingOptions
{
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    public int TimeoutMs { get; set; } = 2_500;
    public int MaxRetries { get; set; } = 0;
    public int CacheHours { get; set; } = 24;
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta";
}

// Turns "cheap noise cancelling headphones under 4000" into structured
// filters with Gemini's JSON mode. The heuristic parser always runs first and
// fills any field the model leaves empty, so the endpoint degrades instead of
// failing. Parsed queries are cached by text hash for a day: the second
// identical search costs one Redis GET.
public sealed class GeminiQueryParser(
    IHttpClientFactory httpClientFactory,
    IOptions<QueryUnderstandingOptions> options,
    ICacheService? cache,
    ILogger<GeminiQueryParser> logger) : INaturalQueryParser
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly QueryUnderstandingOptions _options = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.ApiKey);

    public async Task<ParsedNaturalQuery> ParseAsync(string query, CancellationToken cancellationToken = default)
    {
        var heuristic = HeuristicQueryParser.Parse(query);
        if (string.IsNullOrWhiteSpace(query) || !IsConfigured)
            return new ParsedNaturalQuery(heuristic, "heuristic", 0, false);

        // Short product/brand lookups (up to four words, e.g. "iphone 17 pro
        // max") are handled in 0ms by the heuristic parser without paying a
        // ~1.5s LLM round trip before search can start. The heuristic already
        // extracts brands, categories, storage, colours and price bounds.
        if (query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 4)
            return new ParsedNaturalQuery(heuristic, "heuristic", 0, false);

        var key = CacheKey(query);
        if (cache is not null)
        {
            var cached = await cache.GetAsync<CachedQuery>(key, cancellationToken);
            if (cached is not null)
                return new ParsedNaturalQuery(cached.Filters, cached.Parser, 0, true);
        }

        var stopwatch = Stopwatch.StartNew();
        var parsed = await RequestAsync(query, cancellationToken);
        stopwatch.Stop();

        if (parsed is null)
        {
            logger.LogInformation(
                "ai_call kind=query_parse model={Model} chars={Chars} latency_ms={Latency} status=fallback",
                _options.Model, query.Length, stopwatch.ElapsedMilliseconds);
            // Cache the fallback briefly. Without this, every request for a
            // query the model timed out on would pay the timeout again.
            if (cache is not null)
                await cache.SetAsync(
                    key,
                    new CachedQuery(heuristic, "heuristic"),
                    TimeSpan.FromMinutes(15),
                    cancellationToken);
            return new ParsedNaturalQuery(heuristic, "heuristic", stopwatch.ElapsedMilliseconds, false);
        }

        var merged = Merge(parsed, heuristic);
        if (cache is not null)
            await cache.SetAsync(
                key,
                new CachedQuery(merged, "gemini"),
                TimeSpan.FromHours(Math.Clamp(_options.CacheHours, 1, 24 * 7)),
                cancellationToken);

        return new ParsedNaturalQuery(merged, "gemini", stopwatch.ElapsedMilliseconds, false);
    }

    private async Task<NaturalQueryFilters?> RequestAsync(string query, CancellationToken ct)
    {
        var body = new
        {
            contents = new[] { new { role = "user", parts = new[] { new { text = Prompt(query) } } } },
            generationConfig = new
            {
                responseMimeType = "application/json",
                responseSchema = new
                {
                    type = "OBJECT",
                    properties = new
                    {
                        brand = new { type = "STRING" },
                        category = new { type = "STRING", @enum = ProductVocabulary.Categories },
                        storage = new { type = "STRING" },
                        color = new { type = "STRING" },
                        condition = new { type = "STRING", @enum = new[] { "new", "used", "refurbished", "open_box", "unknown" } },
                        min_price = new { type = "NUMBER" },
                        max_price = new { type = "NUMBER" },
                        keywords = new { type = "STRING" },
                    },
                    required = new[] { "brand", "category", "storage", "color", "condition", "min_price", "max_price", "keywords" },
                },
                temperature = 0,
                maxOutputTokens = 192,
            },
        };

        var client = httpClientFactory.CreateClient("ai-query");
        var url = $"{_options.BaseUrl.TrimEnd('/')}/models/{_options.Model}:generateContent";
        var timeoutMs = Math.Clamp(_options.TimeoutMs, 500, 15_000);

        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = JsonContent.Create(body),
                };
                request.Headers.TryAddWithoutValidation("x-goog-api-key", _options.ApiKey);
                using var response = await client.SendAsync(request, timeout.Token);
                if (response.IsSuccessStatusCode)
                {
                    var payload = await response.Content.ReadFromJsonAsync<GenerateContentResponse>(JsonOptions, timeout.Token);
                    var text = payload?.Candidates?.FirstOrDefault()?.Content?.Parts?.FirstOrDefault()?.Text;
                    var parsed = ParsePayload(text, query);
                    logger.LogInformation(
                        "ai_call kind=query_parse model={Model} chars={Chars} prompt_tokens={PromptTokens} completion_tokens={CompletionTokens} status={Status}",
                        _options.Model, query.Length,
                        payload?.UsageMetadata?.PromptTokenCount ?? 0,
                        payload?.UsageMetadata?.CandidatesTokenCount ?? 0,
                        parsed is null ? "invalid_json" : "ok");
                    if (parsed is not null || attempt >= _options.MaxRetries) return parsed;
                    continue;
                }

                var retryable = response.StatusCode is HttpStatusCode.TooManyRequests
                    or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                logger.LogInformation(
                    "ai_call kind=query_parse model={Model} chars={Chars} status=http_{Status}",
                    _options.Model, query.Length, (int)response.StatusCode);
                if (!retryable || attempt >= _options.MaxRetries) return null;
                await Task.Delay(TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt)), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException or JsonException)
            {
                logger.LogInformation(
                    "ai_call kind=query_parse model={Model} chars={Chars} status={Status}",
                    _options.Model, query.Length, ex is TaskCanceledException ? "timeout" : "network_error");
                if (attempt >= _options.MaxRetries) return null;
                await Task.Delay(TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt)), ct);
            }
        }
    }

    private static NaturalQueryFilters? ParsePayload(string? text, string query)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;

            var brand = Clean(root, "brand", 60);
            var category = Clean(root, "category", 40);
            if (category is not null && !ProductVocabulary.Categories.Contains(category, StringComparer.OrdinalIgnoreCase))
                category = null;
            var storage = Clean(root, "storage", 40);
            var color = Clean(root, "color", 60);
            var condition = Clean(root, "condition", 30)?.ToLowerInvariant();
            if (condition is not (null or "new" or "used" or "refurbished" or "open_box" or "unknown"))
                condition = null;
            if (condition == "unknown") condition = null;

            var minPrice = Price(root, "min_price");
            var maxPrice = Price(root, "max_price");
            if (minPrice is not null && maxPrice is not null && minPrice > maxPrice)
                (minPrice, maxPrice) = (maxPrice, minPrice);

            var keywords = Clean(root, "keywords", 300) ?? query;

            return new NaturalQueryFilters(
                brand, category, storage, color, condition, minPrice, maxPrice, keywords);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static NaturalQueryFilters Merge(NaturalQueryFilters model, NaturalQueryFilters heuristic)
        => new(
            model.Brand ?? heuristic.Brand,
            model.Category ?? heuristic.Category,
            model.Storage ?? heuristic.Storage,
            model.Color ?? heuristic.Color,
            model.Condition ?? heuristic.Condition,
            model.MinPrice ?? heuristic.MinPrice,
            model.MaxPrice ?? heuristic.MaxPrice,
            string.IsNullOrWhiteSpace(model.KeyPhrase) ? heuristic.KeyPhrase : model.KeyPhrase);

    private static decimal? Price(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element)) return null;
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDecimal(out var value))
            return null;
        // The prompt asks for 0 when the query states no price, so 0 is the
        // "unknown" sentinel, never a real budget.
        return value > 0 && value <= 100_000_000 ? value : null;
    }

    private static string? Clean(JsonElement root, string name, int max)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
            return null;
        var value = element.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(value)
            || value.Equals("null", StringComparison.OrdinalIgnoreCase)
            || value.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            || value.Equals("any", StringComparison.OrdinalIgnoreCase))
            return null;
        return value.Length <= max ? value : value[..max].Trim();
    }

    private string CacheKey(string query)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(query.Trim().ToLowerInvariant())));
        return $"nlq:v2:{_options.Model}:{hash.ToLowerInvariant()}";
    }

    private static string Prompt(string query) =>
        $"""
        Convert this shopping query into structured product filters for a price tracker.
        Fill brand, category, storage, color, condition, min_price, max_price when the
        query states them; use an empty string for unknown text fields and 0 for
        unknown prices. category must be one of: {string.Join(", ", ProductVocabulary.Categories)}.
        condition must be one of: new, used, refurbished, open_box, unknown.
        keywords should keep the descriptive product words (what is being bought).
        Do not invent filters that the query does not state.

        Query: {query}
        """;

    private sealed record CachedQuery(NaturalQueryFilters Filters, string Parser);

    private sealed class GenerateContentResponse
    {
        [JsonPropertyName("candidates")]
        public List<Candidate>? Candidates { get; set; }

        [JsonPropertyName("usageMetadata")]
        public Usage? UsageMetadata { get; set; }
    }

    private sealed class Candidate
    {
        [JsonPropertyName("content")]
        public Content? Content { get; set; }
    }

    private sealed class Content
    {
        [JsonPropertyName("parts")]
        public List<Part>? Parts { get; set; }
    }

    private sealed class Part
    {
        [JsonPropertyName("text")]
        public string? Text { get; set; }
    }

    private sealed class Usage
    {
        [JsonPropertyName("promptTokenCount")]
        public int PromptTokenCount { get; set; }

        [JsonPropertyName("candidatesTokenCount")]
        public int CandidatesTokenCount { get; set; }
    }
}
