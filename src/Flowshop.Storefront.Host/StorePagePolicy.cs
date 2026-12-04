using Flowshop.BuildingBlocks.Storefront;
using Flowshop.Modules.Tenancy.Contracts;
using Microsoft.AspNetCore.OutputCaching;

namespace Flowshop.Storefront.Host;

/// <summary>
/// Caches rendered pages of live stores in the shared output cache (Redis), keyed by host + path and
/// tagged with the store, so the Platform API can clear one store's pages when its products or theme change.
/// Never caches previews, errors, or anything that sets a cookie.
/// </summary>
public sealed class StorePagePolicy : IOutputCachePolicy
{
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(5);

    /// <summary>Per-shopper pages: never cached.</summary>
    private static readonly string[] Private = ["/cart", "/checkout", "/orders", "/search", "/__flowshop"];

    public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken ct)
    {
        var http = context.HttpContext;
        var path = http.Request.Path;
        var cacheable = http.Items[typeof(StoreInfo)] is StoreInfo { IsLive: true }
                        && HttpMethods.IsGet(http.Request.Method)
                        && !path.StartsWithSegments("/assets")   // static files: browser/CDN caching instead
                        && !path.StartsWithSegments("/__preview")
                        && !path.StartsWithSegments("/health")
                        && !Private.Any(p => path.StartsWithSegments(p))
                        && !path.Value!.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

        context.EnableOutputCaching = cacheable;
        context.AllowCacheLookup = cacheable;
        context.AllowCacheStorage = cacheable;
        context.AllowLocking = true; // many shoppers hitting a cold page → one render
        if (cacheable)
        {
            var store = (StoreInfo)http.Items[typeof(StoreInfo)]!;
            context.Tags.Add(StorefrontPages.Tag(store.Id));
            context.ResponseExpirationTimeSpan = Duration;
            context.CacheVaryByRules.VaryByHost = true;
            // Only query values that change the page are part of the key (random ?utm=... can't flood the cache).
            context.CacheVaryByRules.QueryKeys = new Microsoft.Extensions.Primitives.StringValues(["page", "variant"]);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken ct) => ValueTask.CompletedTask;

    public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken ct)
    {
        var response = context.HttpContext.Response;
        if (response.StatusCode != StatusCodes.Status200OK || response.Headers.SetCookie.Count > 0)
            context.AllowCacheStorage = false;
        return ValueTask.CompletedTask;
    }
}
