namespace Dealio.Infrastructure.Ai;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Dealio.Application.Interfaces.Services;

public sealed class EmbeddingOptions
{
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "gemini-embedding-001";
    public int Dimensions { get; set; } = 768;
    public int BatchSize { get; set; } = 64;
    public int MaxRetries { get; set; } = 3;
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta";

    // Chosen by eval/matching/evaluate.py; see the README table. Kept in
    // configuration so a bad choice is a config change, not a recompile.
    public double MatchThreshold { get; set; } = 0.79;
}

// Gemini embeddings behind IEmbeddingService. The provider is one class so a
// swap (OpenAI, a local model) only replaces this file and its options.
public sealed class GeminiEmbeddingService(
    IHttpClientFactory httpClientFactory,
    IOptions<EmbeddingOptions> options,
    ILogger<GeminiEmbeddingService> logger) : IEmbeddingService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly EmbeddingOptions _options = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.ApiKey);

    public int Dimensions => _options.Dimensions;

    public string Model => _options.Model;

    public async Task<float[]?> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        var results = await EmbedBatchAsync([text], cancellationToken);
        return results.Count > 0 ? results[0] : null;
    }

    public async Task<IReadOnlyList<float[]?>> EmbedBatchAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken = default)
    {
        var results = new float[]?[texts.Count];
        if (!IsConfigured || texts.Count == 0) return results;

        var batchSize = Math.Clamp(_options.BatchSize, 1, 100);
        for (var offset = 0; offset < texts.Count; offset += batchSize)
        {
            var slice = texts.Skip(offset).Take(batchSize).ToArray();
            var vectors = await RequestBatchAsync(slice, cancellationToken);
            for (var i = 0; i < vectors.Count && i < slice.Length; i++)
                results[offset + i] = vectors[i];
        }

        return results;
    }

    private async Task<IReadOnlyList<float[]?>> RequestBatchAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken)
    {
        var body = new
        {
            requests = texts.Select(text => new
            {
                model = $"models/{_options.Model}",
                content = new { parts = new[] { new { text } } },
                outputDimensionality = _options.Dimensions,
            }),
        };

        var client = httpClientFactory.CreateClient("ai-embeddings");
        var url = $"{_options.BaseUrl.TrimEnd('/')}/models/{_options.Model}:batchEmbedContents";
        var characters = texts.Sum(t => t.Length);

        for (var attempt = 0; ; attempt++)
        {
            var stopwatch = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = JsonContent.Create(body),
                };
                request.Headers.TryAddWithoutValidation("x-goog-api-key", _options.ApiKey);
                using var response = await client.SendAsync(request, cancellationToken);
                stopwatch.Stop();

                if (response.IsSuccessStatusCode)
                {
                    var payload = await response.Content.ReadFromJsonAsync<BatchEmbeddingResponse>(JsonOptions, cancellationToken);
                    // The column is vector(768); a provider that ignores
                    // outputDimensionality must not poison the index.
                    var vectors = payload?.Embeddings?
                        .Select(e => e.Values is { Count: > 0 } values && values.Count == _options.Dimensions
                            ? values.ToArray()
                            : null)
                        .ToList() ?? [];

                    var valid = vectors.Count(v => v is not null);
                    LogCall(texts.Count, characters, stopwatch.ElapsedMilliseconds, valid, "ok");
                    if (valid == 0 && vectors.Count > 0)
                    {
                        logger.LogWarning(
                            "Embedding response contained no {Dimensions}-dimension vectors",
                            _options.Dimensions);
                    }

                    return vectors;
                }

                if (!ShouldRetry(response.StatusCode) || attempt >= _options.MaxRetries)
                {
                    var bodyText = await response.Content.ReadAsStringAsync(cancellationToken);
                    LogCall(texts.Count, characters, stopwatch.ElapsedMilliseconds, 0, $"http_{(int)response.StatusCode}");
                    logger.LogWarning(
                        "Embedding call failed after {Attempts} attempt(s): HTTP {Status} — {Body}",
                        attempt + 1, (int)response.StatusCode, Truncate(bodyText, 400));
                    return [];
                }

                LogCall(texts.Count, characters, stopwatch.ElapsedMilliseconds, 0, $"retry_{(int)response.StatusCode}");
                await DelayBeforeRetryAsync(response, attempt, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                stopwatch.Stop();
                LogCall(texts.Count, characters, stopwatch.ElapsedMilliseconds, 0, "network_error");
                if (attempt >= _options.MaxRetries)
                {
                    logger.LogWarning(ex, "Embedding call failed (network/timeout) after {Attempts} attempt(s)", attempt + 1);
                    return [];
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250 * Math.Pow(2, attempt) + Random.Shared.Next(50, 200)), cancellationToken);
            }
        }
    }

    private static bool ShouldRetry(HttpStatusCode status)
        => status is HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private static async Task DelayBeforeRetryAsync(HttpResponseMessage response, int attempt, CancellationToken ct)
    {
        var retryAfter = response.Headers.RetryAfter?.Delta;
        var delay = retryAfter ?? TimeSpan.FromMilliseconds(300 * Math.Pow(2, attempt) + Random.Shared.Next(50, 250));
        await Task.Delay(delay > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : delay, ct);
    }

    // Embedding responses carry no usage block, so tokens are estimated from
    // characters (a conservative ~4 chars/token) and labelled as such.
    private void LogCall(int items, int characters, long latencyMs, int vectors, string status)
    {
        var estimatedTokens = (int)Math.Ceiling(characters / 4.0);
        logger.LogInformation(
            "ai_call kind=embedding model={Model} items={Items} latency_ms={LatencyMs} input_tokens_estimated={Tokens} status={Status} vectors={Vectors}",
            _options.Model, items, latencyMs, estimatedTokens, status, vectors);
    }

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..max];

    private sealed class BatchEmbeddingResponse
    {
        [JsonPropertyName("embeddings")]
        public List<EmbeddingValues>? Embeddings { get; set; }
    }

    private sealed class EmbeddingValues
    {
        [JsonPropertyName("values")]
        public List<float>? Values { get; set; }
    }
}
