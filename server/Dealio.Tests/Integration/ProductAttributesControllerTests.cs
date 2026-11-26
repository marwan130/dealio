namespace Dealio.Tests.Integration;

using System.Net;
using System.Text.Json;
using FluentAssertions;
using Dealio.Domain.Entities;
using Dealio.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

public sealed class ProductAttributesControllerTests : TestBase
{
    [Fact]
    public async Task Extract_ReturnsTheStoredRow_WithoutOverwritingIt()
    {
        var productId = await SeedProductAsync();
        var seededAt = DateTime.UtcNow.AddHours(-3);

        using (var scope = CreateServiceScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.ProductAttributes.Add(new ProductAttribute
            {
                ProductId = productId,
                Brand = "SeedBrand",
                Model = "Seed Model",
                Storage = "256GB",
                Color = "Black",
                Condition = "new",
                Source = "gemini",
                ModelName = "seed-model",
                UpdatedAt = seededAt,
            });
            await db.SaveChangesAsync();
        }

        var response = await Client.PostAsync($"/v1/products/{productId}/attributes/extract", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("brand").GetString().Should().Be("SeedBrand");
        data.GetProperty("source").GetString().Should().Be("gemini");
        data.GetProperty("cached").GetBoolean().Should().BeTrue();

        using var verifyScope = CreateServiceScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var row = await verifyDb.ProductAttributes.SingleAsync(a => a.ProductId == productId);
        row.Brand.Should().Be("SeedBrand");
        row.Source.Should().Be("gemini");
        row.UpdatedAt.Should().BeCloseTo(seededAt, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Extract_UnknownProduct_ReturnsNotFound()
    {
        var response = await Client.PostAsync($"/v1/products/{Guid.NewGuid()}/attributes/extract", null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_WithoutExtraction_ReturnsNotFound()
    {
        var productId = await SeedProductAsync();

        var response = await Client.GetAsync($"/v1/products/{productId}/attributes");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
