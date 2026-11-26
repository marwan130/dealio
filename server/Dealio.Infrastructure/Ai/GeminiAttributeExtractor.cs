namespace Dealio.Infrastructure.Ai;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Dealio.Application.Ai;
using Dealio.Application.Interfaces.Services;

public sealed class AttributeExtractionOptions
{
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    public int TimeoutMs { get; set; } = 8_000;
    public int MaxRetries { get; set; } = 2;
    public int CacheHours { get; set; } = 168;
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta";
}

// Gemini structured-output extraction with a Redis cache in front and a
// deterministic parser behind. The cache key is the title hash, so the same
// marketplace title costs one call per week at most.
public sealed class GeminiAttributeExtractor(
    IHttpClientFactory httpClientFactory,
    IOptions<AttributeExtractionOptions> options,
    ICacheService? cache,
    ILogger<GeminiAttributeExtractor> logger) : IProductAttributeExtractor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly AttributeExtractionOptions _options = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.ApiKey);

    public async Task<ProductAttributesResult> ExtractAsync(string title, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title))
            return ProductAttributesResult.Heuristic(title ?? string.Empty, _options.Model);

        var key = CacheKey(title);
        if (cache is not null)
        {
            var cached = await cache.GetAsync<ProductAttributesResult>(key, cancellationToken);
            if (cached is not null) return cached with { Cached = true, LatencyMs = 0 };
        }

        if (!IsConfigured) return ProductAttributesResult.Heuristic(title, _options.Model);

        var result = await RequestAsync(title, cancellationToken);
        var usedFallback = result is null;
        if (result is null) result = ProductAttributesResult.Heuristic(title, _options.Model);

        if (cache is not null)
        {
            // A provider outage is transient: cache the heuristic answer for
            // minutes, not for the full week, so a recovered provider is used
            // again soon after.
            var ttl = usedFallback
                ? TimeSpan.FromMinutes(15)
                : TimeSpan.FromHours(Math.Clamp(_options.CacheHours, 1, 24 * 30));
            await cache.SetAsync(key, result, ttl, cancellationToken);
        }

        return result;
    }

    private async Task<ProductAttributesResult?> RequestAsync(string title, CancellationToken cancellationToken)
    {
        var body = new
        {
            contents = new[] { new { role = "user", parts = new[] { new { text = Prompt(title) } } } },
            generationConfig = new
            {
                responseMimeType = "application/json",
                responseSchema = new
                {
                    type = "OBJECT",
                    properties = new
                    {
                        brand = new { type = "STRING" },
                        model = new { type = "STRING" },
                        storage = new { type = "STRING" },
                        color = new { type = "STRING" },
                        condition = new { type = "STRING", @enum = new[] { "new", "used", "refurbished", "open_box", "unknown" } },
                    },
                    required = new[] { "brand", "model", "storage", "color", "condition" },
                },
                temperature = 0,
                maxOutputTokens = 256,
            },
        };

        var client = httpClientFactory.CreateClient("ai-attributes");
        var url = $"{_options.BaseUrl.TrimEnd('/')}/models/{_options.Model}:generateContent";

        for (var attempt = 0; ; attempt++)
        {
            var stopwatch = Stopwatch.StartNew();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(_options.TimeoutMs, 1_000, 30_000)));

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = JsonContent.Create(body),
                };
                request.Headers.TryAddWithoutValidation("x-goog-api-key", _options.ApiKey);
                using var response = await client.SendAsync(request, timeout.Token);
                stopwatch.Stop();

                if (response.IsSuccessStatusCode)
                {
                    var payload = await response.Content.ReadFromJsonAsync<GenerateContentResponse>(JsonOptions, timeout.Token);
                    var text = payload?.Candidates?.FirstOrDefault()?.Content?.Parts?.FirstOrDefault()?.Text;
                    var parsed = ParsePayload(text, title);
                    if (parsed is null)
                    {
                        Log(title.Length, stopwatch.ElapsedMilliseconds, payload, "invalid_json");
                        if (attempt >= _options.MaxRetries) return null;
                        await Task.Delay(TimeSpan.FromMilliseconds(250 * Math.Pow(2, attempt)), cancellationToken);
                        continue;
                    }

                    Log(title.Length, stopwatch.ElapsedMilliseconds, payload, "ok");
                    return new ProductAttributesResult(
                        parsed.Brand,
                        parsed.Model,
                        parsed.Storage,
                        parsed.Color,
                        parsed.Condition,
                        "gemini",
                        _options.Model,
                        payload?.UsageMetadata?.PromptTokenCount ?? 0,
                        payload?.UsageMetadata?.CandidatesTokenCount ?? 0,
                        stopwatch.ElapsedMilliseconds,
                        false);
                }

                var retryable = response.StatusCode is HttpStatusCode.TooManyRequests
                    or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                var bodyText = await response.Content.ReadAsStringAsync(timeout.Token);
                Log(title.Length, stopwatch.ElapsedMilliseconds, null, $"http_{(int)response.StatusCode}");
                logger.LogWarning(
                    "Attribute extraction failed after {Attempts} attempt(s): HTTP {Status} — {Body}",
                    attempt + 1, (int)response.StatusCode, Truncate(bodyText, 400));

                if (!retryable || attempt >= _options.MaxRetries) return null;
                await DelayAsync(response, attempt, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is TaskCanceledException or HttpRequestException)
            {
                stopwatch.Stop();
                Log(title.Length, stopwatch.ElapsedMilliseconds, null, ex is TaskCanceledException ? "timeout" : "network_error");
                if (attempt >= _options.MaxRetries) return null;
                await Task.Delay(TimeSpan.FromMilliseconds(250 * Math.Pow(2, attempt)), cancellationToken);
            }
        }
    }

    private static ProductAttributesResult? ParsePayload(string? text, string title)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var brand = Clean(root, "brand", 80);
            var model = Clean(root, "model", 160);
            var storage = Clean(root, "storage", 40);
            var color = Clean(root, "color", 60);
            var condition = Clean(root, "condition", 30)?.ToLowerInvariant();

            if (condition is not (null or "new" or "used" or "refurbished" or "open_box" or "unknown"))
                condition = "unknown";

            // The model is allowed to infer a brand/model, but condition and
            // colour must be grounded in the title. Otherwise a plain retail
            // title comes back as "new" and an unstated colour is invented.
            if (!HasConditionCue(title)) condition = "unknown";
            if (color is not null && !TitleContains(title, color)) color = null;
            if (storage is not null && !StorageShape.IsMatch(storage)) storage = null;
            if (storage is not null && !TitleContains(title, storage)) storage = null;

            // A response with every field empty is useless; fall back.
            if (brand is null && model is null && storage is null && color is null && condition is null)
                return null;

            return new ProductAttributesResult(
                brand, model, storage, color, condition ?? "unknown",
                "gemini", string.Empty, 0, 0, 0, false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool HasConditionCue(string title)
        => Regex.IsMatch(
            title,
            @"\b(new|sealed|used|pre-owned|refurbished|renewed|open box|open-box)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex StorageShape = new(
        @"^\d+(?:\.\d+)?\s?(GB|TB)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool TitleContains(string title, string value)
    {
        var normalizedTitle = NormalizeForMatch(title);
        var normalizedValue = NormalizeForMatch(value);
        return normalizedValue.Length > 0 && normalizedTitle.Contains(normalizedValue, StringComparison.Ordinal);
    }

    private static string NormalizeForMatch(string value)
        => Regex.Replace(value.ToLowerInvariant().Replace("grey", "gray"), @"[^a-z0-9]+", " ").Trim();

    private static string? Clean(JsonElement root, string name, int max)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
            return null;
        var value = element.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(value) || value.Equals("null", StringComparison.OrdinalIgnoreCase)
            || value.Equals("unknown", StringComparison.OrdinalIgnoreCase) && name != "condition")
            return null;
        return value.Length <= max ? value : value[..max].Trim();
    }

    private string CacheKey(string title)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(title.Trim().ToLowerInvariant())));
        return $"attributes:v3:{_options.Model}:{hash.ToLowerInvariant()}";
    }

    private static string Prompt(string title) =>
        $"""
        Extract structured product attributes from this marketplace title.
        Return JSON with exactly these string fields: brand, model, storage, color, condition.
        Use an empty string when a field is not stated. condition must be one of:
        new, used, refurbished, open_box, unknown.
        Do not guess; do not include marketing copy.

        Title: {title}
        """;

    private static async Task DelayAsync(HttpResponseMessage response, int attempt, CancellationToken ct)
    {
        var retryAfter = response.Headers.RetryAfter?.Delta;
        var delay = retryAfter ?? TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt));
        await Task.Delay(delay > TimeSpan.FromSeconds(8) ? TimeSpan.FromSeconds(8) : delay, ct);
    }

    private void Log(int titleLength, long latencyMs, GenerateContentResponse? payload, string status)
    {
        logger.LogInformation(
            "ai_call kind=attributes model={Model} title_chars={Chars} latency_ms={LatencyMs} prompt_tokens={PromptTokens} completion_tokens={CompletionTokens} status={Status}",
            _options.Model, titleLength, latencyMs,
            payload?.UsageMetadata?.PromptTokenCount ?? 0,
            payload?.UsageMetadata?.CandidatesTokenCount ?? 0,
            status);
    }

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..max];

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
