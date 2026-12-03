using Flowshop.BuildingBlocks.Caching;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Flowshop.ServiceDefaults;

/// <summary>
/// Publishes invalidated keys on a Redis channel; every instance (including this one) listens and
/// drops its in-process copy. Combined with HybridCache, reads stay in-process fast and changes
/// show up everywhere within milliseconds.
/// </summary>
public sealed class RedisCacheInvalidator(IConnectionMultiplexer redis, HybridCache cache) : ICacheInvalidator
{
    public static readonly RedisChannel Channel = RedisChannel.Literal("flowshop:cache-invalidate");

    public async Task InvalidateAsync(string key, CancellationToken ct = default)
    {
        await cache.RemoveAsync(key, ct); // Redis copy + ours
        await redis.GetSubscriber().PublishAsync(Channel, key);
    }
}

public sealed class CacheInvalidationListener(IConnectionMultiplexer redis, HybridCache cache, ILogger<CacheInvalidationListener> logger)
    : IHostedService
{
    public async Task StartAsync(CancellationToken ct) =>
        await redis.GetSubscriber().SubscribeAsync(RedisCacheInvalidator.Channel, (_channel, key) =>
        {
            if (key.IsNullOrEmpty) return;
            _ = cache.RemoveAsync(key.ToString()).AsTask().ContinueWith(
                t => logger.LogWarning(t.Exception, "Could not drop cached {Key}", key.ToString()), TaskContinuationOptions.OnlyOnFaulted);
        });

    public Task StopAsync(CancellationToken ct) => redis.GetSubscriber().UnsubscribeAsync(RedisCacheInvalidator.Channel);
}
