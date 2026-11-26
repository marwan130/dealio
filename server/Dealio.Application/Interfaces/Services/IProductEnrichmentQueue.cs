namespace Dealio.Application.Interfaces.Services;

public interface IProductEnrichmentQueue
{
    // Writes an outbox row in the same unit of work as the product write, so
    // a committed product always has a pending embedding job and a rolled
    // back one has none.
    Task EnqueueEmbeddingAsync(Guid productId, CancellationToken cancellationToken = default);

    // Same contract for LLM attribute extraction. The product import never
    // waits on the provider.
    Task EnqueueAttributesAsync(Guid productId, CancellationToken cancellationToken = default);
}
