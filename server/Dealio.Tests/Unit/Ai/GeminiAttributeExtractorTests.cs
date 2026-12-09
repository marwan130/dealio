namespace Dealio.Tests.Unit.Ai;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Dealio.Infrastructure.Ai;

public sealed class GeminiAttributeExtractorTests
{
    [Fact]
    public async Task ExtractAsync_ParsesValidatedProviderFields()
    {
        var handler = new AiResponseHandler((_, _) => Task.FromResult(AiHttp.GeminiResponse("""
            {"brand":"Samsung","model":"Galaxy S25","storage":"256GB","color":"Black","condition":"new"}
            """)));
        var extractor = Create(handler);

        var result = await extractor.ExtractAsync("Samsung Galaxy S25 256GB Black New");

        Assert.Equal("Samsung", result.Brand);
        Assert.Equal("Galaxy S25", result.Model);
        Assert.Equal("256GB", result.Storage);
        Assert.Equal("Black", result.Color);
        Assert.Equal("new", result.Condition);
        Assert.Equal("gemini", result.Source);
        Assert.Equal(12, result.PromptTokens);
        Assert.Equal(8, result.CompletionTokens);
    }

    [Fact]
    public async Task ExtractAsync_MalformedProviderOutputFallsBackAndCachesBriefly()
    {
        var handler = new AiResponseHandler((_, _) => Task.FromResult(AiHttp.GeminiResponse("not json")));
        var cache = new AiMemoryCache();
        var extractor = Create(handler, cache);

        var first = await extractor.ExtractAsync("Apple iPhone 16 128GB Black");
        var second = await extractor.ExtractAsync("Apple iPhone 16 128GB Black");

        Assert.Equal("heuristic", first.Source);
        Assert.Equal("Apple", first.Brand);
        Assert.Equal("128GB", first.Storage);
        Assert.True(second.Cached);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task ExtractAsync_RetryableProviderFailureRetriesThenReturnsResult()
    {
        var attempts = 0;
        var handler = new AiResponseHandler((_, _) => Task.FromResult(
            ++attempts == 1
                ? AiHttp.GeminiResponse("", 503)
                : AiHttp.GeminiResponse("""{"brand":"Sony","model":"WH-1000XM5","condition":"unknown"}""")));
        var extractor = Create(handler, retries: 1);

        var result = await extractor.ExtractAsync("Sony WH-1000XM5 headphones");

        Assert.Equal("Sony", result.Brand);
        Assert.Equal("gemini", result.Source);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task ExtractAsync_UnconfiguredProviderUsesHeuristicWithoutHttp()
    {
        var handler = new AiResponseHandler((_, _) => throw new InvalidOperationException("No request expected"));
        var extractor = Create(handler, apiKey: "");

        var result = await extractor.ExtractAsync("Dell XPS 13 512GB");

        Assert.Equal("Dell", result.Brand);
        Assert.Equal("heuristic", result.Source);
        Assert.Equal(0, handler.RequestCount);
    }

    private static GeminiAttributeExtractor Create(
        HttpMessageHandler handler,
        AiMemoryCache? cache = null,
        int retries = 0,
        string apiKey = "test-key")
    {
        var options = Options.Create(new AttributeExtractionOptions
        {
            ApiKey = apiKey,
            MaxRetries = retries,
            TimeoutMs = 1_000,
            BaseUrl = "https://example.test/v1beta",
        });
        return new GeminiAttributeExtractor(
            AiHttp.Factory(handler),
            options,
            cache,
            NullLogger<GeminiAttributeExtractor>.Instance);
    }
}
