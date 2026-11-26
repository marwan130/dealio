namespace Dealio.Tests.Integration;

using System.Globalization;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Dealio.Application.Interfaces.Services;
using Dealio.Domain.Entities;
using Dealio.Infrastructure.Persistence;
using Dealio.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pgvector;

public sealed class NaturalSearchTests : TestBase
{
    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IEmbeddingService>();
        services.AddSingleton<IEmbeddingService>(new FakeEmbeddingService());
    }

    [Fact]
    public async Task Search_MarketFilter_KeepsOnlyProductsWithAListingInThatMarket()
    {
        var (egyptProductId, saudiProductId) = await SeedTwoMarketCatalogAsync();

        var egypt = await SearchAsync("wireless gadget", market: "EG");
        var egyptItems = Items(egypt);
        egyptItems.Should().ContainSingle();
        egyptItems[0].GetProperty("productId").GetGuid().Should().Be(egyptProductId);
        egyptItems[0].GetProperty("lowestPrice").GetDecimal().Should().Be(5000m);
        egyptItems[0].GetProperty("currency").GetString().Should().Be("EGP");
        egyptItems[0].GetProperty("storeCount").GetInt32().Should().Be(1);

        var saudi = await SearchAsync("wireless gadget", market: "SA");
        var saudiItems = Items(saudi);
        saudiItems.Should().ContainSingle();
        saudiItems[0].GetProperty("productId").GetGuid().Should().Be(saudiProductId);
        saudiItems[0].GetProperty("lowestPrice").GetDecimal().Should().Be(3000m);
        saudiItems[0].GetProperty("currency").GetString().Should().Be("SAR");
    }

    [Fact]
    public async Task Search_PriceFilterAndHydration_UseOnlyTheSelectedMarketListings()
    {
        var productId = await SeedDualMarketProductAsync();

        // The Egyptian listing is 5000 EGP, the Saudi one 100 SAR. A market
        // scoped search must not let the other market's cheap price either
        // satisfy the filter or show up in the card.
        var egypt = await SearchAsync("wireless gadget", market: "EG", maxPrice: 6000m);
        var egyptItems = Items(egypt);
        egyptItems.Should().ContainSingle();
        egyptItems[0].GetProperty("productId").GetGuid().Should().Be(productId);
        egyptItems[0].GetProperty("lowestPrice").GetDecimal().Should().Be(5000m);
        egyptItems[0].GetProperty("currency").GetString().Should().Be("EGP");
        egyptItems[0].GetProperty("storeCount").GetInt32().Should().Be(1);

        var saudi = await SearchAsync("wireless gadget", market: "SA", maxPrice: 200m);
        var saudiItems = Items(saudi);
        saudiItems.Should().ContainSingle();
        saudiItems[0].GetProperty("lowestPrice").GetDecimal().Should().Be(100m);
        saudiItems[0].GetProperty("currency").GetString().Should().Be("SAR");

        // 5000 EGP is above a 200 budget, so the EG market has no match even
        // though the same product is 100 SAR elsewhere.
        var excluded = await SearchAsync("wireless gadget", market: "EG", maxPrice: 200m);
        Items(excluded).Should().BeEmpty();
        excluded.GetProperty("totalElements").GetInt32().Should().Be(0);
    }

    private async Task<JsonElement> SearchAsync(
        string query,
        string? market = null,
        decimal? maxPrice = null)
    {
        var url = $"/v1/products/natural-search?q={Uri.EscapeDataString(query)}";
        if (market is not null) url += $"&market={market}";
        if (maxPrice.HasValue)
            url += $"&maxPrice={maxPrice.Value.ToString(CultureInfo.InvariantCulture)}";

        var response = await Client.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("data").Clone();
    }

    private static List<JsonElement> Items(JsonElement data)
        => data.GetProperty("content").EnumerateArray().ToList();

    private async Task<(Guid Egypt, Guid Saudi)> SeedTwoMarketCatalogAsync()
    {
        using var scope = CreateServiceScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        EnsureCurrencies(db);

        var egyptStore = Store("Cairo Tech", "EG", "EGP");
        var saudiStore = Store("Riyadh Tech", "SA", "SAR");
        var egyptProduct = new Product { Name = "Nova Gizmo Egypt", Brand = "Nova" };
        var saudiProduct = new Product { Name = "Nova Gizmo Saudi", Brand = "Nova" };

        db.StoreProductListings.AddRange(
            Listing(egyptProduct, egyptStore, 5000m, "EGP"),
            Listing(saudiProduct, saudiStore, 3000m, "SAR"));
        await db.SaveChangesAsync();

        db.ProductEmbeddings.AddRange(
            Embedding(egyptProduct.ProductId, 0.01f),
            Embedding(saudiProduct.ProductId, 0.02f));
        await db.SaveChangesAsync();

        return (egyptProduct.ProductId, saudiProduct.ProductId);
    }

    private async Task<Guid> SeedDualMarketProductAsync()
    {
        using var scope = CreateServiceScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        EnsureCurrencies(db);

        var egyptStore = Store("Cairo Tech", "EG", "EGP");
        var saudiStore = Store("Riyadh Tech", "SA", "SAR");
        var product = new Product { Name = "Nova Gizmo Dual", Brand = "Nova" };

        db.StoreProductListings.AddRange(
            Listing(product, egyptStore, 5000m, "EGP"),
            Listing(product, saudiStore, 100m, "SAR"));
        await db.SaveChangesAsync();

        db.ProductEmbeddings.Add(Embedding(product.ProductId, 0.01f));
        await db.SaveChangesAsync();

        return product.ProductId;
    }

    private static void EnsureCurrencies(ApplicationDbContext db)
    {
        db.Currencies.AddRange(
            new Currency { Code = "EGP", Name = "Egyptian Pound", Symbol = "E£" },
            new Currency { Code = "SAR", Name = "Saudi Riyal", Symbol = "SAR" });
    }

    private static Store Store(string name, string country, string currency) => new()
    {
        Name = name,
        BaseUrl = $"https://{name.Replace(" ", string.Empty).ToLowerInvariant()}.example",
        Country = country,
        CurrencyCode = currency,
    };

    private static StoreProductListing Listing(
        Product product,
        Store store,
        decimal price,
        string currency) => new()
        {
            Product = product,
            Store = store,
            ProductUrl = $"{store.BaseUrl}/products/{product.Name.Replace(" ", "-").ToLowerInvariant()}",
            PriceHistories =
            [
                new PriceHistory
                {
                    Price = price,
                    CurrencyCode = currency,
                    RecordedAt = DateTime.UtcNow.AddHours(-1),
                    ScrapedAt = DateTime.UtcNow.AddHours(-1),
                },
            ],
        };

    private static ProductEmbedding Embedding(Guid productId, float offset) => new()
    {
        ProductId = productId,
        Embedding = new Vector(FakeEmbeddingService.Vector(offset)),
        Model = FakeEmbeddingService.ModelName,
        SourceHash = new string('a', 64),
        UpdatedAtUtc = DateTime.UtcNow,
    };
}
