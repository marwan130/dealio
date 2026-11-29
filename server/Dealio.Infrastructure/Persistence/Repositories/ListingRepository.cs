namespace Dealio.Infrastructure.Persistence.Repositories;

using Microsoft.EntityFrameworkCore;
using Dealio.Application.Interfaces.Repositories;
using Dealio.Domain.Entities;

public class ListingRepository : IListingRepository
{
    private readonly ApplicationDbContext _context;

    public ListingRepository(ApplicationDbContext context)
        => _context = context;

    public async Task<IEnumerable<StoreProductListing>> GetAllAsync()
        => await _context.StoreProductListings
                         .AsNoTracking()
                         .Include(l => l.Product)
                         .Include(l => l.Store)
                         .Include(l => l.PriceHistories)
                         .ToListAsync();

    public async Task<IEnumerable<StoreProductListing>> GetByProductIdAsync(Guid productId)
        => await _context.StoreProductListings
                         .AsNoTracking()
                         .Include(l => l.Product)
                         .Include(l => l.Store)
                         .Include(l => l.PriceHistories)
                         .Where(l => l.ProductId == productId)
                         .ToListAsync();

    public async Task<IEnumerable<StoreProductListing>> GetByStoreIdAsync(Guid storeId)
        => await _context.StoreProductListings
                         .AsNoTracking()
                         .Include(l => l.Product)
                         .Include(l => l.Store)
                         .Include(l => l.PriceHistories)
                         .Where(l => l.StoreId == storeId)
                         .ToListAsync();

    public async Task<IEnumerable<StoreProductListing>> GetActiveListingsAsync(int page = 0, int size = 100)
        => await _context.StoreProductListings
                         .AsNoTracking()
                         .Include(l => l.Product)
                         .Include(l => l.Store)
                         .Include(l => l.PriceHistories)
                         .Where(l => l.IsActive)
                         .OrderBy(l => l.ListingId)
                         .Skip(Math.Max(page, 0) * Math.Clamp(size, 1, 500))
                         .Take(Math.Clamp(size, 1, 500))
                         .ToListAsync();

    public async Task<IEnumerable<StoreProductListing>> GetActiveListingsFilteredByPreferencesAsync(string? query = null, int? categoryId = null, Guid? storeId = null, decimal? minPrice = null, decimal? maxPrice = null, string? currencyCode = null, int page = 0, int size = 100)
    {
        var listingsQuery = _context.StoreProductListings
            .AsNoTracking()
            .Include(l => l.Product)
            .ThenInclude(product => product.Images)
            .Include(l => l.Store)
            .Include(l => l.PriceHistories.OrderByDescending(history => history.RecordedAt).Take(1))
            .AsSplitQuery()
            .Where(l => l.IsActive);

        if (!string.IsNullOrWhiteSpace(query))
        {
            var searchTerm = $"%{query.Trim()}%";
            listingsQuery = listingsQuery.Where(l =>
                EF.Functions.ILike(l.Product.Name, searchTerm)
                || (l.Product.Brand != null && EF.Functions.ILike(l.Product.Brand, searchTerm)));
        }

        if (categoryId.HasValue)
        {
            listingsQuery = listingsQuery.Where(l => l.Product.CategoryId == categoryId.Value);
        }

        if (storeId.HasValue)
        {
            listingsQuery = listingsQuery.Where(l => l.StoreId == storeId.Value);
        }

        if (!string.IsNullOrEmpty(currencyCode))
        {
            listingsQuery = listingsQuery.Where(l => l.Store.CurrencyCode == currencyCode);
        }

        if (minPrice.HasValue || maxPrice.HasValue)
        {
            listingsQuery = listingsQuery.Where(listing => listing.PriceHistories
                .OrderByDescending(history => history.RecordedAt)
                .Select(history => (decimal?)history.Price)
                .FirstOrDefault() != null);

            if (minPrice.HasValue)
                listingsQuery = listingsQuery.Where(listing => listing.PriceHistories
                    .OrderByDescending(history => history.RecordedAt)
                    .Select(history => (decimal?)history.Price)
                    .FirstOrDefault() >= minPrice.Value);
            if (maxPrice.HasValue)
                listingsQuery = listingsQuery.Where(listing => listing.PriceHistories
                    .OrderByDescending(history => history.RecordedAt)
                    .Select(history => (decimal?)history.Price)
                    .FirstOrDefault() <= maxPrice.Value);

            return await listingsQuery
                .OrderBy(listing => listing.ListingId)
                .Skip(Math.Max(page, 0) * Math.Clamp(size, 1, 500))
                .Take(Math.Clamp(size, 1, 500))
                .ToListAsync();
        }

        return await listingsQuery
            .OrderBy(l => l.ListingId)
            .Skip(Math.Max(page, 0) * Math.Clamp(size, 1, 500))
            .Take(Math.Clamp(size, 1, 500))
            .ToListAsync();
    }

    public async Task<StoreProductListing?> GetByIdAsync(Guid listingId)
        => await _context.StoreProductListings
                         .Include(l => l.Product)
                         .Include(l => l.Store)
                         .Include(l => l.PriceHistories)
                         .FirstOrDefaultAsync(l => l.ListingId == listingId);

    public async Task<StoreProductListing?> GetByUrlAsync(string url)
    {
        var normalizedUrl = NormalizeProductUrl(url);
        var listings = await _context.StoreProductListings
            .Include(l => l.Product)
            .Include(l => l.Store)
            .Include(l => l.PriceHistories)
            .Where(l => l.ProductUrl == url || l.ProductUrl == normalizedUrl)
            .ToListAsync();

        return listings.FirstOrDefault()
            ?? (await _context.StoreProductListings
                .Include(l => l.Product)
                .Include(l => l.Store)
                .Include(l => l.PriceHistories)
                .ToListAsync())
            .FirstOrDefault(l => NormalizeProductUrl(l.ProductUrl) == normalizedUrl);
    }

    public async Task AddAsync(StoreProductListing listing)
    {
        await _context.StoreProductListings.AddAsync(listing);
        await _context.SaveChangesAsync();
    }

    public async Task UpdateAsync(StoreProductListing listing)
    {
        _context.StoreProductListings.Update(listing);
        await _context.SaveChangesAsync();
    }

    public async Task DeleteAsync(StoreProductListing listing)
    {
        _context.StoreProductListings.Remove(listing);
        await _context.SaveChangesAsync();
    }

    public async Task SetExcludedAsync(Guid listingId, bool excluded)
    {
        await _context.StoreProductListings
            .Where(listing => listing.ListingId == listingId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(listing => listing.IsExcluded, excluded));
    }

    private static string NormalizeProductUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url.Trim();

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }
}
