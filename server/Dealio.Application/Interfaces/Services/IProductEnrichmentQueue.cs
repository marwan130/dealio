namespace Dealio.Application.Interfaces.Services;

public interface IProductEnrichmentQueue
{
    // Writes an outbox row in the same unit of work as the product write, so
    // a committed product always has a pending attribute job and a rolled
    // back one has none. The product import never waits on the provider.
    Task EnqueueAttributesAsync(Guid productId, CancellationToken cancellationToken = default);
}
