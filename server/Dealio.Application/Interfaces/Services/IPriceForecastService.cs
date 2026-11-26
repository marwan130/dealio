namespace Dealio.Application.Interfaces.Services;

using Dealio.Application.DTOs.Products;

public interface IPriceForecastService
{
    // Never throws for provider failures and never returns null: the product
    // page calls this on load, so a missing service is a quiet
    // Available=false, not a broken page.
    Task<PriceForecastResponse> GetAsync(Guid productId, CancellationToken cancellationToken = default);
}
