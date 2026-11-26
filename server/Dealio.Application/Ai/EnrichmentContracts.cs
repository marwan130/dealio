namespace Dealio.Application.Ai;

public sealed record EnrichmentJobPayload(
    int SchemaVersion,
    Guid MessageId,
    Guid ProductId,
    DateTime OccurredAtUtc);

public static class EnrichmentRouting
{
    public const string EmbeddingMessageType = "product.embedding.requested.v1";
    public const string AttributesMessageType = "product.attributes.requested.v1";
    public const string WorkExchange = "dealio.work.v1";
    public const string EmbeddingQueue = "product.embedding.api.v1";
    public const string AttributesQueue = "product.attributes.api.v1";
    public const string DeadLetterExchange = "dealio.dead.v1";
}
