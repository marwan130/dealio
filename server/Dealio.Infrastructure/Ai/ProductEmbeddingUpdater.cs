namespace Dealio.Infrastructure.Ai;

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pgvector;
using Dealio.Application.Ai;
using Dealio.Application.Interfaces.Services;
using Dealio.Infrastructure.Persistence;
using Dealio.Infrastructure.Persistence.Entities;

public interface IProductEmbeddingUpdater
{
    Task<bool> UpdateAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<int> UpdatePendingAsync(int max, CancellationToken cancellationToken = default);
}

// Owns "product -> text -> vector -> ProductEmbeddings row". Both the
// RabbitMQ consumer and the recovery sweep call this, so the rules (text
// builder, hash skip, batch size) live in exactly one place.
public sealed class ProductEmbeddingUpdater(
    ApplicationDbContext db,
    IEmbeddingService embeddingService,
    ILogger<ProductEmbeddingUpdater> logger) : IProductEmbeddingUpdater
{
    public async Task<bool> UpdateAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        if (!embeddingService.IsConfigured) return false;

        var product = await LoadProductsAsync([productId], cancellationToken);
        if (product.Count == 0) return false;

        var written = await WriteEmbeddingsAsync(product, cancellationToken);
        return written > 0;
    }

    public async Task<int> UpdatePendingAsync(int max, CancellationToken cancellationToken = default)
    {
        if (!embeddingService.IsConfigured) return 0;

        // Missing rows and rows embedded by a previous model both need work:
        // vectors from different models are not comparable.
        var pendingIds = await db.Products.AsNoTracking()
            .Where(p => !db.ProductEmbeddings.Any(e =>
                e.ProductId == p.ProductId && e.Model == embeddingService.Model))
            .OrderBy(p => p.CreatedAt)
            .Take(Math.Clamp(max, 1, 500))
            .Select(p => p.ProductId)
            .ToListAsync(cancellationToken);
        if (pendingIds.Count == 0) return 0;

        var products = await LoadProductsAsync(pendingIds, cancellationToken);
        return await WriteEmbeddingsAsync(products, cancellationToken);
    }

    private async Task<List<ProductText>> LoadProductsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken)
    {
        var products = await db.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.ProductId))
            .Select(p => new ProductText(
                p.ProductId,
                p.Name,
                p.Brand,
                p.Category != null ? p.Category.Name : null))
            .ToListAsync(cancellationToken);
        if (products.Count == 0) return products;

        var ids = products.Select(p => p.ProductId).ToArray();
        var specs = await db.ProductSpecs.AsNoTracking()
            .Where(s => ids.Contains(s.ProductId))
            .Select(s => new { s.ProductId, s.SpecsJson })
            .ToListAsync(cancellationToken);
        var attributeLookup = specs.ToDictionary(
            s => s.ProductId,
            s => ParseSpecValues(s.SpecsJson));

        return products
            .Select(p => p with { Attributes = attributeLookup.GetValueOrDefault(p.ProductId) ?? [] })
            .ToList();
    }

    private async Task<int> WriteEmbeddingsAsync(
        IReadOnlyList<ProductText> products,
        CancellationToken cancellationToken)
    {
        if (products.Count == 0) return 0;

        var ids = products.Select(p => p.ProductId).ToArray();
        var existing = await db.ProductEmbeddings
            .Where(e => ids.Contains(e.ProductId))
            .ToDictionaryAsync(e => e.ProductId, cancellationToken);

        var stale = new List<(ProductText Product, string Text, string Hash)>();
        foreach (var product in products)
        {
            var text = EmbeddingTextBuilder.Build(
                product.Name, product.Brand, product.Category, product.Attributes);
            var hash = EmbeddingTextBuilder.Fingerprint(text);
            if (existing.TryGetValue(product.ProductId, out var row)
                && row.SourceHash == hash
                && row.Model == embeddingService.Model)
                continue;
            stale.Add((product, text, hash));
        }

        if (stale.Count == 0) return 0;

        var vectors = await embeddingService.EmbedBatchAsync(
            stale.Select(s => s.Text).ToArray(), cancellationToken);

        var now = DateTime.UtcNow;
        var written = 0;
        for (var i = 0; i < stale.Count; i++)
        {
            if (vectors.Count <= i || vectors[i] is not { Length: > 0 } values) continue;

            var (product, _, hash) = stale[i];
            if (existing.TryGetValue(product.ProductId, out var row))
            {
                row.Embedding = new Vector(values);
                row.Model = embeddingService.Model;
                row.SourceHash = hash;
                row.UpdatedAtUtc = now;
            }
            else
            {
                db.ProductEmbeddings.Add(new ProductEmbedding
                {
                    ProductId = product.ProductId,
                    Embedding = new Vector(values),
                    Model = embeddingService.Model,
                    SourceHash = hash,
                    UpdatedAtUtc = now,
                });
            }

            written++;
        }

        if (written > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
            logger.LogDebug("Stored {Count} product embedding(s)", written);
        }

        return written;
    }

    private static List<string> ParseSpecValues(string? specsJson)
    {
        if (string.IsNullOrWhiteSpace(specsJson)) return [];
        try
        {
            var fields = JsonSerializer.Deserialize<List<SpecField>>(specsJson);
            return fields?
                .Where(f => !string.IsNullOrWhiteSpace(f.Value))
                .Select(f => $"{f.Label}: {f.Value}")
                .Take(12)
                .ToList() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private sealed record ProductText(Guid ProductId, string Name, string? Brand, string? Category)
    {
        public List<string> Attributes { get; init; } = [];
    }

    private sealed class SpecField
    {
        public string Label { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
    }
}
