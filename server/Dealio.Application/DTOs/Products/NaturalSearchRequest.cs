namespace Dealio.Application.DTOs.Products;

using Dealio.Application.Ai;

public class NaturalSearchRequest
{
    public string Query { get; set; } = string.Empty;
    public int Limit { get; set; } = 24;

    // Optional explicit overrides. The UI's own filters win over anything the
    // parser inferred, so a user's price box is never silently widened.
    public string? Brand { get; set; }
    public long? CategoryId { get; set; }
    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public string? SortBy { get; set; }
    public string? Market { get; set; }
}

public class NaturalSearchResponse
{
    public string Query { get; set; } = string.Empty;

    // "vector" when the pgvector index produced the ranking, "keyword" when
    // the embedding provider was unavailable and the text fallback ran.
    public string Source { get; set; } = "vector";
    public string Parser { get; set; } = "heuristic";
    public NaturalQueryFilters Filters { get; set; } = null!;
    public List<ProductSummaryResponse> Content { get; set; } = new();
    public int TotalElements { get; set; }
    public long TookMs { get; set; }
    public bool EmbeddingCached { get; set; }
    public long EmbeddingMs { get; set; }
    public long RetrievalMs { get; set; }
    public long ParseMs { get; set; }

    // True when the parser-derived hard filters matched nothing and search
    // fell back to vector similarity alone. The echoed Filters stay as
    // understood, so callers can show "no exact match" honestly.
    public bool Relaxed { get; set; }

    // True when the selected market had no listings and the shared catalog
    // was searched unscoped instead. The client can flag the result as a
    // cross-market match instead of showing an empty grid.
    public bool MarketFallback { get; set; }
}
