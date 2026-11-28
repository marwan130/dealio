namespace Dealio.Application.DTOs.Products;

// A spec-sheet request for a product that is not in the catalog yet. The
// model researches the product by name, so a watched store page never has
// to be scraped just to read its specification block.
public class ProductSpecsResearchRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Brand { get; set; }
    public string? Category { get; set; }
    public string? Description { get; set; }
    public string? Market { get; set; }
}
