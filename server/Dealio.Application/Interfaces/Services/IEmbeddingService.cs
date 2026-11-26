namespace Dealio.Application.Interfaces.Services;

public interface IEmbeddingService
{
    bool IsConfigured { get; }
    int Dimensions { get; }
    string Model { get; }

    // Returns null when the call fails; callers treat that as "no vector yet"
    // and the recovery sweep retries later.
    Task<float[]?> EmbedAsync(string text, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<float[]?>> EmbedBatchAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken = default);
}
