namespace Dealio.Tests.Unit.Ai;

using Dealio.Application.Ai;

public class EmbeddingTextBuilderTests
{
    [Fact]
    public void Build_IncludesTitleBrandCategoryAndAttributes()
    {
        var text = EmbeddingTextBuilder.Build(
            "Sony WH-1000XM5 Wireless Headphones",
            "Sony",
            "Audio",
            ["Battery: 30 hours", "Driver: 30 mm"]);

        Assert.Contains("title: sony wh 1000xm5 wireless headphones", text);
        Assert.Contains("brand: sony", text);
        Assert.Contains("category: audio", text);
        Assert.Contains("attribute: battery 30 hours", text);
    }

    [Fact]
    public void Build_SkipsEmptyParts()
    {
        var text = EmbeddingTextBuilder.Build("  AirPods 4 ", null, "", []);

        Assert.Equal("title: airpods 4", text);
    }

    [Fact]
    public void Normalize_KeepsWordOrderAndDropsDuplicates()
    {
        var value = EmbeddingTextBuilder.Normalize("Sony Sony WH-1000XM5 / Black");

        Assert.Equal("sony wh 1000xm5 black", value);
    }

    [Fact]
    public void Build_TruncatesLongInput()
    {
        var text = EmbeddingTextBuilder.Build(new string('a', 5000));

        Assert.Equal(1200, text.Length);
    }

    [Fact]
    public void Fingerprint_IsStableAndSensitive()
    {
        var first = EmbeddingTextBuilder.Fingerprint("title: iphone 15");
        var second = EmbeddingTextBuilder.Fingerprint("title: iphone 15");
        var third = EmbeddingTextBuilder.Fingerprint("title: iphone 16");

        Assert.Equal(first, second);
        Assert.NotEqual(first, third);
        Assert.Equal(64, first.Length);
    }
}
