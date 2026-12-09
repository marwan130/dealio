namespace Dealio.Tests.Unit.Ai;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Dealio.Infrastructure.Ai;

public sealed class GeminiQueryParserTests
{
    [Fact]
    public async Task ParseAsync_UsesValidatedModelFieldsAndHeuristicFallbacks()
    {
        var handler = new AiResponseHandler((_, _) => Task.FromResult(AiHttp.GeminiResponse("""
            {"brand":"Samsung","category":"Mobile Phones","storage":"256GB","color":"Black","condition":"new","min_price":0,"max_price":0,"keywords":"Galaxy phone"}
            """)));
        var parser = Create(handler);

        var result = await parser.ParseAsync("new Samsung Galaxy phone with 256GB storage under 20000 EGP");

        Assert.Equal("gemini", result.Parser);
        Assert.Equal("Samsung", result.Filters.Brand);
        Assert.Equal("Mobile Phones", result.Filters.Category);
        Assert.Equal("256GB", result.Filters.Storage);
        Assert.Equal("new", result.Filters.Condition);
        Assert.Equal(20_000m, result.Filters.MaxPrice);
        Assert.Equal("Galaxy phone", result.Filters.KeyPhrase);
    }

    [Fact]
    public async Task ParseAsync_UsesHeuristicWithoutProviderForShortProductQueries()
    {
        var handler = new AiResponseHandler((_, _) => throw new InvalidOperationException("No request expected"));
        var parser = Create(handler);

        var result = await parser.ParseAsync("iPhone 17 Pro Max");

        Assert.Equal("heuristic", result.Parser);
        Assert.Equal("Apple", result.Filters.Brand);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task ParseAsync_RetryableProviderFailureFallsBackToHeuristics()
    {
        var handler = new AiResponseHandler((_, _) => Task.FromResult(AiHttp.GeminiResponse("", 503)));
        var parser = Create(handler, retries: 1);

        var result = await parser.ParseAsync("wireless headphones for travel under 8000 EGP");

        Assert.Equal("heuristic", result.Parser);
        Assert.Equal(8_000m, result.Filters.MaxPrice);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task ParseAsync_CachesSuccessfulResult()
    {
        var handler = new AiResponseHandler((_, _) => Task.FromResult(AiHttp.GeminiResponse("""
            {"brand":"","category":"Audio","storage":"","color":"","condition":"unknown","min_price":0,"max_price":0,"keywords":"noise cancelling headphones"}
            """)));
        var cache = new AiMemoryCache();
        var parser = Create(handler, cache);
        var query = "find me noise cancelling headphones for long flights";

        var first = await parser.ParseAsync(query);
        var second = await parser.ParseAsync(query);

        Assert.Equal("gemini", first.Parser);
        Assert.True(second.Cached);
        Assert.Equal(first.Filters, second.Filters);
        Assert.Equal(1, handler.RequestCount);
    }

    private static GeminiQueryParser Create(
        HttpMessageHandler handler,
        AiMemoryCache? cache = null,
        int retries = 0)
        => new(
            AiHttp.Factory(handler),
            Options.Create(new QueryUnderstandingOptions
            {
                ApiKey = "test-key",
                MaxRetries = retries,
                TimeoutMs = 1_000,
                BaseUrl = "https://example.test/v1beta",
            }),
            cache,
            NullLogger<GeminiQueryParser>.Instance);
}
