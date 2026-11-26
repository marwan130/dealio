namespace Dealio.Tests.Unit.Ai;

using Dealio.Application.Ai;

public class HeuristicAttributeParserTests
{
    [Theory]
    [InlineData("Apple iPhone 15 Pro Max 256GB Natural Titanium - Refurbished", "Apple", "256GB", "Natural Titanium", "refurbished")]
    [InlineData("Samsung Galaxy S24 Ultra 12GB 512GB Titanium Gray", "Samsung", "512GB", "Titanium Gray", "unknown")]
    [InlineData("Sony WH-1000XM5 Wireless Headphones Black", "Sony", null, "Black", "unknown")]
    [InlineData("Dell XPS 13 9340 Ultra 7 16GB 512GB", "Dell", "512GB", null, "unknown")]
    public void Parse_ExtractsExpectedFields(
        string title, string? brand, string? storage, string? color, string condition)
    {
        var result = HeuristicAttributeParser.Parse(title);

        Assert.Equal(brand, result.Brand);
        Assert.Equal(storage, result.Storage);
        Assert.Equal(color, result.Color);
        Assert.Equal(condition, result.Condition);
        Assert.Equal("heuristic", result.Source);
    }

    [Fact]
    public void Parse_ChoosesLargestCapacityAsStorage()
    {
        var result = HeuristicAttributeParser.Parse("Lenovo ThinkPad X1 Carbon 32GB 1TB");

        Assert.Equal("1TB", result.Storage);
    }

    [Fact]
    public void Parse_RemovesBrandStorageAndColorFromModel()
    {
        var result = HeuristicAttributeParser.Parse("Apple iPhone 15 Pro Max 256GB Natural Titanium");

        Assert.Equal("iPhone 15 Pro Max", result.Model);
    }

    [Fact]
    public void Parse_UnknownBrandDoesNotInventOne()
    {
        var result = HeuristicAttributeParser.Parse("Mystery Gadget 128GB Black");

        Assert.Null(result.Brand);
        Assert.Equal("128GB", result.Storage);
    }
}
