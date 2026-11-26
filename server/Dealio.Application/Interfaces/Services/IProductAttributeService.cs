namespace Dealio.Application.Interfaces.Services;

using Dealio.Application.DTOs.Products;

public interface IProductAttributeService
{
    Task<ProductAttributesResponse?> GetAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<ProductAttributesResponse?> ExtractAndStoreAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<ProductAttributesResponse> ParseTitleAsync(string title, CancellationToken cancellationToken = default);
}
