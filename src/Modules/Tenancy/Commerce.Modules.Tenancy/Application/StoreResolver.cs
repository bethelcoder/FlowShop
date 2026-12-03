using Commerce.Modules.Tenancy.Contracts;
using Commerce.Modules.Tenancy.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Commerce.Modules.Tenancy.Application;

public sealed class TenancyOptions
{
    /// <summary>Stores live at {subdomain}.{RootDomain}, e.g. acme.shops.localhost in development.</summary>
    public string RootDomain { get; set; } = "shops.localhost";
}

public interface IStoreResolver
{
    Task<StoreInfo?> ResolveByHostAsync(string host, CancellationToken ct = default);
}

/// <summary>Finds the store for an incoming storefront request from its host name. Cached briefly.</summary>
public sealed class StoreResolver(TenancyDbContext db, IMemoryCache cache, IOptions<TenancyOptions> options) : IStoreResolver
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);

    public async Task<StoreInfo?> ResolveByHostAsync(string host, CancellationToken ct = default)
    {
        var hostName = HostParser.Normalize(host);
        if (hostName.Length == 0) return null;

        if (cache.TryGetValue(CacheKey(hostName), out StoreInfo? cached)) return cached;

        var subdomain = HostParser.GetSubdomain(hostName, options.Value.RootDomain);
        var store = subdomain is not null
            ? await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Subdomain == subdomain, ct)
            : await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.CustomDomain == hostName, ct);

        var info = store is null ? null : StoreService.ToInfo(store);
        cache.Set(CacheKey(hostName), info, CacheFor);
        return info;
    }

    private static string CacheKey(string host) => $"tenancy:host:{host}";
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
