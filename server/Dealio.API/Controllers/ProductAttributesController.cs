namespace Dealio.API.Controllers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Dealio.Application.DTOs.Common;
using Dealio.Application.DTOs.Products;
using Dealio.Application.Interfaces.Services;

[ApiController]
[Route("v1/products")]
public sealed class ProductAttributesController(IProductAttributeService attributes) : ControllerBase
{
    [HttpGet("{productId:guid}/attributes")]
    [AllowAnonymous]
    public async Task<IActionResult> Get(Guid productId, CancellationToken ct)
    {
        var result = await attributes.GetAsync(productId, ct);
        return result is null
            ? NotFound(ApiResponse<ProductAttributesResponse>.Fail("NOT_FOUND", "No extracted attributes for this product yet."))
            : Ok(ApiResponse<ProductAttributesResponse>.Ok(result));
    }

    // Public because it is part of the product page; rate limited because it
    // may reach the provider on the first request. An existing row is returned
    // as-is: attributes derive from the title, and letting an anonymous caller
    // re-run extraction would burn provider quota and let it overwrite data
    // that search filters depend on. The enrichment worker owns refreshes.
    [HttpPost("{productId:guid}/attributes/extract")]
    [AllowAnonymous]
    [EnableRateLimiting("search")]
    public async Task<IActionResult> Extract(Guid productId, CancellationToken ct)
    {
        var existing = await attributes.GetAsync(productId, ct);
        if (existing is not null)
            return Ok(ApiResponse<ProductAttributesResponse>.Ok(existing, "Attributes already extracted."));

        var result = await attributes.ExtractAndStoreAsync(productId, ct);
        return result is null
            ? NotFound(ApiResponse<ProductAttributesResponse>.Fail("NOT_FOUND", "Product not found."))
            : Ok(ApiResponse<ProductAttributesResponse>.Ok(result, "Attributes extracted."));
    }

    // Used by the eval harness and by the import pipeline's dry runs. It
    // never writes a product row.
    [HttpPost("attributes/parse")]
    [AllowAnonymous]
    [EnableRateLimiting("search")]
    public async Task<IActionResult> Parse([FromBody] ParseTitleRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 500)
            return BadRequest(ApiResponse<ProductAttributesResponse>.Fail("VALIDATION_ERROR", "Title is required (max 500 characters)."));

        var result = await attributes.ParseTitleAsync(request.Title, ct);
        return Ok(ApiResponse<ProductAttributesResponse>.Ok(result));
    }
}
