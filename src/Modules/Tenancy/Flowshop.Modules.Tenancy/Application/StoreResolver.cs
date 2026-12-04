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

    /// <summary>Merchants point a CNAME here (e.g. "domains.flowshop.co.za"); it should resolve to <see cref="CustomDomainIps"/>.</summary>
    public string CustomDomainTarget { get; set; } = "domains.shops.localhost";

    /// <summary>Our public IP addresses, for bare domains (mamaskitchen.co.za) that can't use a CNAME.</summary>
    public string[] CustomDomainIps { get; set; } = [];

    /// <summary>DEVELOPMENT ONLY: treat *.localhost domains as verified and pointing here (no real DNS on a laptop).</summary>
    public bool TrustLocalhostDomains { get; set; }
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
            // A merchant's own domain counts once it is verified (even before DNS points here, so a
            // shopper who arrives early still gets the right store).
            var store = subdomain is not null
                ? await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Subdomain == subdomain, token)
                : await (from d in db.Domains.AsNoTracking()
                         join s in db.Stores.AsNoTracking() on d.StoreId equals s.Id
                         where d.Hostname == hostName && d.VerifiedAt != null
                         select s).FirstOrDefaultAsync(token);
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
