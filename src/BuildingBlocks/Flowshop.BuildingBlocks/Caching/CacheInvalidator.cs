using Microsoft.Extensions.Caching.Hybrid;

namespace Flowshop.BuildingBlocks.Caching;

/// <summary>
/// Removes a HybridCache entry everywhere: from Redis and from the in-process copy on every app instance.
/// (HybridCache.RemoveAsync alone only clears Redis and this instance's copy; others would keep a
/// stale copy until it expires.)
/// </summary>
public interface ICacheInvalidator
{
    Task InvalidateAsync(string key, CancellationToken ct = default);
}

/// <summary>Single instance / no Redis: removing locally is enough.</summary>
public sealed class LocalCacheInvalidator(HybridCache cache) : ICacheInvalidator
{
    public Task InvalidateAsync(string key, CancellationToken ct = default) => cache.RemoveAsync(key, ct).AsTask();
}
