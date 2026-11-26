namespace Dealio.Application.DTOs.Products;

public class ProductAttributesResponse
{
    public Guid? ProductId { get; set; }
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
    public bool Cached { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class ParseTitleRequest
{
    public string Title { get; set; } = string.Empty;
}
