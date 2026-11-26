namespace Dealio.Application.Interfaces.Services;

using Dealio.Application.Ai;
using Dealio.Application.DTOs.Products;

public interface INaturalQueryParser
{
    // Never throws for provider failures: degrades to the heuristic parser so
    // search keeps working when the LLM is down or unconfigured.
    Task<ParsedNaturalQuery> ParseAsync(string query, CancellationToken cancellationToken = default);
}

public interface INaturalSearchService
{
    Task<NaturalSearchResponse?> SearchAsync(
        NaturalSearchRequest request,
        CancellationToken cancellationToken = default);
}
