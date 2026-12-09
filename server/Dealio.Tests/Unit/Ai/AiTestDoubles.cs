namespace Dealio.Tests.Unit.Ai;

using Dealio.Application.Interfaces.Services;

internal sealed class AiResponseHandler(
    Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public int RequestCount { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        RequestCount++;
        return respond(request, cancellationToken);
    }
}

internal sealed class AiMemoryCache : ICacheService
{
    private readonly Dictionary<string, object> _items = new(StringComparer.Ordinal);

    public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        => Task.FromResult(_items.TryGetValue(key, out var value) ? (T?)value : default);

    public Task SetAsync<T>(
        string key,
        T value,
        TimeSpan? expiry = null,
        CancellationToken cancellationToken = default)
    {
        _items[key] = value!;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _items.Remove(key);
        return Task.CompletedTask;
    }

    public Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        foreach (var key in _items.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            _items.Remove(key);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default)
        => Task.FromResult(_items.ContainsKey(key));
}

internal static class AiHttp
{
    public static IHttpClientFactory Factory(HttpMessageHandler handler)
    {
        var factory = new Moq.Mock<IHttpClientFactory>();
        factory.Setup(item => item.CreateClient(Moq.It.IsAny<string>()))
            .Returns(() => new HttpClient(handler, disposeHandler: false));
        return factory.Object;
    }

    public static HttpResponseMessage GeminiResponse(string text, int status = 200)
    {
        var payload = new
        {
            candidates = new[]
            {
                new { content = new { parts = new[] { new { text } } } }
            },
            usageMetadata = new { promptTokenCount = 12, candidatesTokenCount = 8 }
        };

        return new HttpResponseMessage((System.Net.HttpStatusCode)status)
        {
            Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(payload),
                System.Text.Encoding.UTF8,
                "application/json")
        };
    }
}
