namespace Dealio.Infrastructure.Ai;

using System.Text.Json;
using Dealio.Application.Ai;
using Dealio.Application.Interfaces.Services;
using Dealio.Domain.Entities;
using Dealio.Infrastructure.Persistence;

public sealed class OutboxProductEnrichmentQueue(ApplicationDbContext db) : IProductEnrichmentQueue
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task EnqueueEmbeddingAsync(Guid productId, CancellationToken cancellationToken = default)
        => await EnqueueAsync(productId, EnrichmentRouting.EmbeddingMessageType, cancellationToken);

    public async Task EnqueueAttributesAsync(Guid productId, CancellationToken cancellationToken = default)
        => await EnqueueAsync(productId, EnrichmentRouting.AttributesMessageType, cancellationToken);

    private async Task EnqueueAsync(Guid productId, string messageType, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var messageId = Guid.NewGuid();
        var payload = new EnrichmentJobPayload(1, messageId, productId, now);

        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = messageId,
            MessageType = messageType,
            RoutingKey = messageType,
            Payload = JsonSerializer.Serialize(payload, JsonOptions),
            CreatedAtUtc = now,
        });

        await db.SaveChangesAsync(cancellationToken);
    }
}
