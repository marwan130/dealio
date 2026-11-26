namespace Dealio.API.Controllers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Dealio.Application.DTOs.Common;
using Dealio.Application.DTOs.Products;
using Dealio.Application.Interfaces.Services;

[ApiController]
[Route("v1/products")]
public sealed class NaturalSearchController(INaturalSearchService search) : ControllerBase
{
    // Natural-language catalog search: the query is parsed into filters,
    // embedded once (cached), and ranked by the pgvector HNSW index. The
    // response echoes the parsed filters so the UI can show them and so
    // eval/search can score understanding separately from retrieval.
    [HttpGet("natural-search")]
    [AllowAnonymous]
    [EnableRateLimiting("search")]
    public async Task<IActionResult> Search(
        [FromQuery] string? q,
        [FromQuery] int limit = 24,
        [FromQuery] string? brand = null,
        [FromQuery] long? categoryId = null,
        [FromQuery] decimal? minPrice = null,
        [FromQuery] decimal? maxPrice = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? market = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2 || q.Trim().Length > 300)
            return BadRequest(ApiResponse<NaturalSearchResponse>.Fail(
                "VALIDATION_ERROR", "Enter a product description between 2 and 300 characters."));

        if (minPrice is < 0 || maxPrice is < 0
            || (minPrice.HasValue && maxPrice.HasValue && minPrice > maxPrice))
            return BadRequest(ApiResponse<NaturalSearchResponse>.Fail(
                "VALIDATION_ERROR", "The price range is invalid."));

        var result = await search.SearchAsync(new NaturalSearchRequest
        {
            Query = q,
            Limit = limit,
            Brand = brand,
            CategoryId = categoryId,
            MinPrice = minPrice,
            MaxPrice = maxPrice,
            SortBy = sortBy,
            Market = market,
        }, ct);

        return result is null
            ? BadRequest(ApiResponse<NaturalSearchResponse>.Fail("VALIDATION_ERROR", "Enter a product description between 2 and 300 characters."))
            : Ok(ApiResponse<NaturalSearchResponse>.Ok(result));
    }
}
