namespace Dealio.Infrastructure.Ai;

using Microsoft.EntityFrameworkCore;
using Dealio.Application.Ai;
using Dealio.Application.DTOs.Products;
using Dealio.Application.Interfaces.Services;
using Dealio.Domain.Entities;
using Dealio.Infrastructure.Persistence;

public sealed class ProductAttributeService(
    ApplicationDbContext db,
    IProductAttributeExtractor extractor) : IProductAttributeService
{
    public async Task<ProductAttributesResponse?> GetAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var row = await db.ProductAttributes.AsNoTracking()
            .FirstOrDefaultAsync(a => a.ProductId == productId, cancellationToken);
        return row is null ? null : ToResponse(row, cached: true);
    }

    public async Task<ProductAttributesResponse?> ExtractAndStoreAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var product = await db.Products.AsNoTracking()
            .Where(p => p.ProductId == productId)
            .Select(p => new { p.ProductId, p.Name })
            .FirstOrDefaultAsync(cancellationToken);
        if (product is null) return null;

        var result = await extractor.ExtractAsync(product.Name, cancellationToken);
        var now = DateTime.UtcNow;

        // Two concurrent extractions for the same product can both see "no
        // row". The loser gets a unique-key violation; retry once as an update
        // instead of returning a 500.
        for (var attempt = 0; ; attempt++)
        {
            var row = await db.ProductAttributes.FirstOrDefaultAsync(a => a.ProductId == productId, cancellationToken);
            var isNew = row is null;
            if (row is null)
            {
                row = new ProductAttribute { ProductId = productId };
                db.ProductAttributes.Add(row);
            }

            Apply(row, result, now);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return ToResponse(row, result.Cached);
            }
            catch (DbUpdateException) when (isNew && attempt == 0)
            {
                db.Entry(row).State = EntityState.Detached;
            }
        }
    }

    private static void Apply(ProductAttribute row, ProductAttributesResult result, DateTime now)
    {
        row.Brand = result.Brand;
        row.Model = result.Model;
        row.Storage = result.Storage;
        row.Color = result.Color;
        row.Condition = result.Condition;
        row.Source = result.Source;
        row.ModelName = result.ModelName;
        row.PromptTokens = result.PromptTokens;
        row.CompletionTokens = result.CompletionTokens;
        row.LatencyMs = result.LatencyMs;
        row.UpdatedAt = now;
    }

    public async Task<ProductAttributesResponse> ParseTitleAsync(string title, CancellationToken cancellationToken = default)
    {
        var result = await extractor.ExtractAsync(title, cancellationToken);
        return new ProductAttributesResponse
        {
            Brand = result.Brand,
            Model = result.Model,
            Storage = result.Storage,
            Color = result.Color,
            Condition = result.Condition,
            Source = result.Source,
            ModelName = result.ModelName,
            PromptTokens = result.PromptTokens,
            CompletionTokens = result.CompletionTokens,
            LatencyMs = result.LatencyMs,
            Cached = result.Cached,
            UpdatedAt = DateTime.UtcNow,
        };
    }

    private static ProductAttributesResponse ToResponse(ProductAttribute row, bool cached) => new()
    {
        ProductId = row.ProductId,
        Brand = row.Brand,
        Model = row.Model,
        Storage = row.Storage,
        Color = row.Color,
        Condition = row.Condition,
        Source = row.Source,
        ModelName = row.ModelName,
        PromptTokens = row.PromptTokens,
        CompletionTokens = row.CompletionTokens,
        LatencyMs = row.LatencyMs,
        Cached = cached,
        UpdatedAt = row.UpdatedAt,
    };
}
