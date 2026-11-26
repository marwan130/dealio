namespace Dealio.Infrastructure.Ai;

using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pgvector;
using Pgvector.EntityFrameworkCore;
using Dealio.Application.Ai;
using Dealio.Application.Interfaces.Services;
using Dealio.Infrastructure.Persistence;

public sealed class ProductMatchingService(
    ApplicationDbContext db,
    IEmbeddingService embeddingService,
    IOptions<EmbeddingOptions> options,
    ILogger<ProductMatchingService> logger) : IProductMatchingService
{
    private readonly EmbeddingOptions _options = options.Value;

    public async Task<ProductMatch?> FindBestMatchAsync(
        string title,
        string? brand,
        long? categoryId,
        CancellationToken cancellationToken = default)
    {
        if (!embeddingService.IsConfigured || string.IsNullOrWhiteSpace(title)) return null;

        try
        {
            var stopwatch = Stopwatch.StartNew();
            var values = await embeddingService.EmbedAsync(title, cancellationToken);
            if (values is not { Length: > 0 }) return null;

            var vector = new Vector(values);
            var threshold = Math.Clamp(_options.MatchThreshold, 0.01, 0.999);

            // Imported listings often arrive without a brand; parse the title
            // so the brand guard still works. The same is done for candidates
            // below via their extracted attributes.
            var incomingBrand = brand;
            if (string.IsNullOrWhiteSpace(incomingBrand))
                incomingBrand = HeuristicAttributeParser.Parse(title).Brand;

            // HNSW orders by cosine distance in the database, so this stays a
            // single round trip even on a large catalog.
            var candidates = await (
                from embedding in db.ProductEmbeddings.AsNoTracking()
                join product in db.Products.AsNoTracking() on embedding.ProductId equals product.ProductId
                where embedding.Model == embeddingService.Model
                where categoryId == null || product.CategoryId == categoryId
                orderby embedding.Embedding.CosineDistance(vector)
                select new
                {
                    product.ProductId,
                    product.Name,
                    product.Brand,
                    AttributeBrand = db.ProductAttributes
                        .Where(a => a.ProductId == product.ProductId)
                        .Select(a => a.Brand)
                        .FirstOrDefault(),
                    Distance = embedding.Embedding.CosineDistance(vector),
                })
                .Take(5)
                .ToListAsync(cancellationToken);

            stopwatch.Stop();
            var best = candidates
                .Select(c => new ProductMatch(
                    c.ProductId,
                    c.Name,
                    c.Brand ?? c.AttributeBrand,
                    1 - c.Distance))
                .Where(c => ProductMatchScorer.IsMatch(c.Similarity, threshold))
                .Where(c => !ProductMatchScorer.BrandsConflict(incomingBrand, c.Brand))
                .Where(c => !ProductMatchScorer.SpecConflict(title, c.Name))
                .OrderByDescending(c => c.Similarity)
                .FirstOrDefault();

            logger.LogInformation(
                "semantic_match candidates={Candidates} best_similarity={Best} threshold={Threshold} matched={Matched} latency_ms={LatencyMs}",
                candidates.Count,
                Math.Round(candidates.Count == 0 ? 0 : 1 - candidates.Min(c => c.Distance), 4),
                threshold,
                best is not null,
                stopwatch.ElapsedMilliseconds);

            return best;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Matching is an enhancement; a provider outage must never stop a
            // product import. The new product gets its own row instead.
            logger.LogWarning(ex, "Semantic matching failed; falling back to a new product row");
            return null;
        }
    }
}
