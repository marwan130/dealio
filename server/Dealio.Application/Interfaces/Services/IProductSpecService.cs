namespace Dealio.Application.Interfaces.Services;

using Dealio.Application.DTOs.Products;

// Researches (and caches) a product's spec sheet with an LLM. Returns
// null when the feature is not configured (no API key) or the provider
// failed ,  callers degrade to "no specs" instead of erroring.
public interface IProductSpecService
{
    Task<ProductSpecsResponse?> GetCachedAsync(Guid productId);
    Task<ProductSpecsResponse?> GenerateAsync(Guid productId);

    // Researches a product that is not in the catalog yet. Nothing is stored
    // because there is no product row to attach the sheet to.
    Task<ProductSpecsResponse?> ResearchByNameAsync(ProductSpecsResearchRequest request);

    bool IsConfigured { get; }
}
