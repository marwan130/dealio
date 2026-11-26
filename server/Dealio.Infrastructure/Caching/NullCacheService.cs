namespace Dealio.Infrastructure.Caching;

using Dealio.Application.Interfaces.Services;

// Stands in for Redis when no connection string is configured. The AI
// features treat the cache as optional, so a no-op keeps them working (just
// uncached) instead of failing dependency injection for every service that
// asks for ICacheService.
public sealed class NullCacheService : ICacheService
{
    public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        => Task.FromResult<T?>(default);

    public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default)
        => Task.FromResult(false);
}
