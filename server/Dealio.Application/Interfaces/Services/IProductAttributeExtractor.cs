namespace Dealio.Application.Interfaces.Services;

using Dealio.Application.Ai;

public interface IProductAttributeExtractor
{
    bool IsConfigured { get; }

    // Always returns a usable result. Provider failures degrade to the local
    // heuristic parser and are marked as such in Source.
    Task<ProductAttributesResult> ExtractAsync(string title, CancellationToken cancellationToken = default);
}
