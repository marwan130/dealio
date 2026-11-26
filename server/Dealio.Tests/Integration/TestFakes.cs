namespace Dealio.Tests.Integration;

using Dealio.Application.Interfaces.Services;

// Deterministic stand-in for the Gemini embedding provider. Integration tests
// that exercise the pgvector read path need a vector without a network call,
// and the model name has to be stable because rows are filtered by it.
internal sealed class FakeEmbeddingService : IEmbeddingService
{
    public const string ModelName = "test-embedding";
    public const int VectorDimensions = 768;

    public bool IsConfigured => true;
    public int Dimensions => VectorDimensions;
    public string Model => ModelName;

    public Task<float[]?> EmbedAsync(string text, CancellationToken cancellationToken = default)
        => Task.FromResult<float[]?>(Vector());

    public Task<IReadOnlyList<float[]?>> EmbedBatchAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<float[]?>>(
            texts.Select(_ => (float[]?)Vector()).ToList());

    public static float[] Vector(float offset = 0f)
    {
        var values = new float[VectorDimensions];
        values[0] = 1f;
        values[1] = offset;
        return values;
    }
}
