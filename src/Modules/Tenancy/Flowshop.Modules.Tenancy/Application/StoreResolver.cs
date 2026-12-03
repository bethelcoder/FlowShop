using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Tenancy.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Tenancy.Application;

public sealed class TenancyOptions
{
    /// <summary>Stores live at {subdomain}.{RootDomain}, e.g. acme.shops.localhost in development.</summary>
    public string RootDomain { get; set; } = "shops.localhost";
}

public interface IStoreResolver
{
    Task<StoreInfo?> ResolveByHostAsync(string host, CancellationToken ct = default);
}

/// <summary>
/// Finds the store for an incoming storefront request from its host name. Cached in HybridCache
/// (in-process + Redis), including "no store here" answers so random host names can't flood the database.
/// </summary>
public sealed class StoreResolver(TenancyDbContext db, HybridCache cache, IOptions<TenancyOptions> options) : IStoreResolver
{
    public async Task<StoreInfo?> ResolveByHostAsync(string host, CancellationToken ct = default)
    {
        var hostName = HostParser.Normalize(host);
        if (hostName.Length == 0) return null;

        var cached = await cache.GetOrCreateAsync(CacheKey(hostName), async token =>
        {
            var subdomain = HostParser.GetSubdomain(hostName, options.Value.RootDomain);
            var store = subdomain is not null
                ? await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Subdomain == subdomain, token)
                : await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.CustomDomain == hostName, token);
            return new CachedStore(store is null ? null : StoreService.ToInfo(store));
        }, cancellationToken: ct);

        return cached.Store;
    }

    internal static string CacheKey(string normalizedHost) => $"tenancy:host:{normalizedHost}";

    /// <summary>Wrapper so "not found" (null) is cached too.</summary>
    public sealed record CachedStore(StoreInfo? Store);
}

public static class HostParser
{
    /// <summary>Lowercases and strips the port: "Acme.Shops.Localhost:5100" → "acme.shops.localhost".</summary>
    public static string Normalize(string host)
    {
        var value = host.Trim().ToLowerInvariant();
        var colon = value.LastIndexOf(':');
        if (colon > 0 && !value.EndsWith(']')) value = value[..colon];
        return value.TrimEnd('.');
    }

    /// <summary>Returns the store subdomain when the host is directly under the root domain, otherwise null.</summary>
    public static string? GetSubdomain(string normalizedHost, string rootDomain)
    {
        var suffix = "." + rootDomain.Trim().ToLowerInvariant();
        if (!normalizedHost.EndsWith(suffix, StringComparison.Ordinal)) return null;
        var sub = normalizedHost[..^suffix.Length];
        return sub.Length == 0 || sub.Contains('.') ? null : sub;
    }
}
