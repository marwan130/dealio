namespace Dealio.Tests.Unit.Ai;

using Dealio.Application.Ai;

public class ProductMatchScorerTests
{
    [Fact]
    public void CosineSimilarity_IdenticalVectors_ReturnsOne()
    {
        float[] vector = [1f, 2f, 3f];

        Assert.Equal(1, ProductMatchScorer.CosineSimilarity(vector, vector), 6);
    }

    [Fact]
    public void CosineSimilarity_OrthogonalVectors_ReturnsZero()
    {
        Assert.Equal(0, ProductMatchScorer.CosineSimilarity([1f, 0f], [0f, 1f]), 6);
    }

    [Fact]
    public void CosineSimilarity_DifferentLengths_ReturnsZero()
    {
        Assert.Equal(0, ProductMatchScorer.CosineSimilarity([1f, 2f], [1f, 2f, 3f]));
    }

    [Theory]
    [InlineData(0.91, 0.9, true)]
    [InlineData(0.9, 0.9, true)]
    [InlineData(0.89, 0.9, false)]
    [InlineData(0.99, 0, false)]
    public void IsMatch_RespectsThreshold(double similarity, double threshold, bool expected)
        => Assert.Equal(expected, ProductMatchScorer.IsMatch(similarity, threshold));

    [Theory]
    [InlineData("Sony", "Sony", false)]
    [InlineData("sony", "SONY", false)]
    [InlineData("Sony", "JBL", true)]
    [InlineData(null, "Sony", false)]
    [InlineData("Sony", "  ", false)]
    public void BrandsConflict_OnlyWhenBothBrandsAreKnownAndDifferent(string? left, string? right, bool expected)
        => Assert.Equal(expected, ProductMatchScorer.BrandsConflict(left, right));

    [Theory]
    // Real matches survive: spacing, punctuation, abbreviations, omitted RAM.
    [InlineData("Apple iPhone 15 Pro Max 256GB Natural Titanium", "Apple iPhone 15 Pro Max 256 GB - Titanium", false)]
    [InlineData("Sony WH-1000XM5 Wireless Noise Cancelling Headphones Black", "Sony WH1000XM5 Bluetooth Headphones - Black", false)]
    [InlineData("Samsung Galaxy S24 Ultra 12GB 512GB Titanium Gray", "Samsung Galaxy S24 Ultra 512GB - Titanium Gray", false)]
    [InlineData("Apple MacBook Air 13-inch M3 8GB 256GB Midnight", "Apple MacBook Air 13 M3 256GB Midnight", false)]
    [InlineData("LG UltraGear 27GP850 27\" QHD 165Hz", "LG 27GP850 UltraGear 27 inch QHD Gaming Monitor", false)]
    // Hard specification conflicts are rejected.
    [InlineData("Apple iPhone 15 Pro Max 256GB", "Apple iPhone 15 Pro Max 512GB", true)]
    [InlineData("Samsung Galaxy S24 Ultra 512GB", "Samsung Galaxy S24+ 512GB", true)]
    [InlineData("Sony WH-1000XM5", "Sony WH-1000XM4", true)]
    [InlineData("Dell XPS 13 9340 Ultra 7", "Dell XPS 15 9530 Ultra 7", true)]
    [InlineData("Garmin Forerunner 265", "Garmin Forerunner 265S", true)]
    [InlineData("Acer Aspire 5 i5 512GB", "Acer Aspire 5 Ryzen 5 512GB", true)]
    [InlineData("TP-Link Deco X50 3-Pack", "TP-Link Deco X50 2-Pack", true)]
    [InlineData("MSI Katana 15 RTX 4050 1TB", "MSI Katana 17 RTX 4050 1TB", true)]
    public void SpecConflict_RejectsHardSpecDifferencesOnly(string left, string right, bool expected)
        => Assert.Equal(expected, ProductMatchScorer.SpecConflict(left, right));
}
