namespace Dealio.Domain.Entities;

// Structured attributes parsed from a marketplace title. One row per product
// (the latest extraction wins) so a product page can show brand/model/storage
// without re-calling the model. Source records whether Gemini or the local
// heuristic parser produced the values.
public class ProductAttribute
{
    public Guid ProductId { get; set; }
    public string? Brand { get; set; }
    public string? Model { get; set; }
    public string? Storage { get; set; }
    public string? Color { get; set; }
    public string? Condition { get; set; }
    public string Source { get; set; } = "heuristic";
    public string ModelName { get; set; } = string.Empty;
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public long LatencyMs { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
