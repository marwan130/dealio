namespace Dealio.Infrastructure.Persistence.Entities;

using Pgvector;

// One embedding per product, stored next to the product instead of on it so
// the Domain project stays free of Postgres-specific vector types. The row is
// optional: a product without a row simply hasn't been processed yet.
public class ProductEmbedding
{
    public Guid ProductId { get; set; }
    public Vector Embedding { get; set; } = new(Array.Empty<float>());
    public string Model { get; set; } = string.Empty;
    // SHA-256 of the text that produced the vector, so a re-enqueue with the
    // same title/brand/category is a no-op instead of a paid call.
    public string SourceHash { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
