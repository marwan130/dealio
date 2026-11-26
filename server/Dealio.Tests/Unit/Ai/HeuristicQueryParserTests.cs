namespace Dealio.Tests.Unit.Ai;

using Dealio.Application.Ai;

public class HeuristicQueryParserTests
{
    [Fact]
    public void Parse_ExtractsCategoryAndBudget()
    {
        var filters = HeuristicQueryParser.Parse("wireless noise cancelling headphones under 4000 EGP");

        Assert.Equal("Audio", filters.Category);
        Assert.Equal(4000m, filters.MaxPrice);
        Assert.Null(filters.MinPrice);
        Assert.Null(filters.Brand);
    }

    [Fact]
    public void Parse_ExtractsBrandAndRange()
    {
        var filters = HeuristicQueryParser.Parse("samsung phones between 10,000 and 20,000");

        Assert.Equal("Samsung", filters.Brand);
        Assert.Equal("Mobile Phones", filters.Category);
        Assert.Equal(10_000m, filters.MinPrice);
        Assert.Equal(20_000m, filters.MaxPrice);
    }

    [Fact]
    public void Parse_ExtractsStorageConditionAndColour()
    {
        var filters = HeuristicQueryParser.Parse("refurbished macbook air 256GB in space gray");

        Assert.Equal("Laptops", filters.Category);
        Assert.Equal("256GB", filters.Storage);
        Assert.Equal("refurbished", filters.Condition);
        Assert.Equal("Space Gray", filters.Color);
    }

    [Fact]
    public void Parse_UsesSuffixedAmountAsBudget()
    {
        var filters = HeuristicQueryParser.Parse("gaming laptop 45000 egp");

        Assert.Equal("Laptops", filters.Category);
        Assert.Equal(45_000m, filters.MaxPrice);
    }

    [Fact]
    public void Parse_LeavesUnknownFieldsNull()
    {
        var filters = HeuristicQueryParser.Parse("something nice for the kitchen");

        Assert.Null(filters.Brand);
        Assert.Null(filters.Category);
        Assert.Null(filters.Storage);
        Assert.Null(filters.MinPrice);
        Assert.Null(filters.MaxPrice);
        Assert.False(filters.HasHardFilters);
        Assert.Equal("something nice for the kitchen", filters.KeyPhrase);
    }

    [Fact]
    public void Parse_DoesNotMatchBrandInsideAnotherWord()
    {
        var filters = HeuristicQueryParser.Parse("hp laptop");

        Assert.Equal("Hp", filters.Brand);
        Assert.Equal("Laptops", filters.Category);

        var noBrand = HeuristicQueryParser.Parse("shipping box for headphones");
        Assert.Null(noBrand.Brand);
    }

    [Theory]
    [InlineData("smart tv", "TVs & Monitors")]
    [InlineData("running watch", "Wearables")]
    [InlineData("robot vacuum", "Home Appliances")]
    [InlineData("ipad keyboard", "Tablets")]
    public void Parse_MapsKeywordsToSeededCategories(string query, string category)
    {
        Assert.Equal(category, HeuristicQueryParser.Parse(query).Category);
    }
}
