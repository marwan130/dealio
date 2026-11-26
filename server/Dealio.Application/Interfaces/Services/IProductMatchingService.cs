namespace Dealio.Application.Interfaces.Services;

public sealed record ProductMatch(Guid ProductId, string Name, string? Brand, double Similarity);

public interface IProductMatchingService
{
    // Returns the best cross-store candidate above the configured threshold,
    // or null when the title does not confidently belong to an existing
    // product. Never throws: matching is an optimisation, not a gate.
    Task<ProductMatch?> FindBestMatchAsync(
        string title,
        string? brand,
        long? categoryId,
        CancellationToken cancellationToken = default);
}
