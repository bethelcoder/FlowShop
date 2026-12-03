using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Tenancy.Domain;
using Flowshop.Modules.Tenancy.Persistence;
using Microsoft.EntityFrameworkCore;
using Flowshop.BuildingBlocks.Caching;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Tenancy.Application;

public sealed class StoreService(TenancyDbContext db, ICacheInvalidator cache, IOptions<TenancyOptions> options, TimeProvider clock)
{
    public async Task<SubdomainAvailability> CheckSubdomainAsync(string subdomain, CancellationToken ct = default)
    {
        var reason = SubdomainRules.Validate(subdomain);
        if (reason is not null) return new(subdomain, false, reason);

        var normalized = subdomain.Trim().ToLowerInvariant();
        var taken = await db.Stores.AnyAsync(s => s.Subdomain == normalized, ct);
        return new(normalized, !taken, taken ? "That address is already taken." : null);
    }

    public async Task<(StoreInfo? Store, string? Error)> CreateStoreAsync(CreateStoreRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120)
            return (null, "Give your store a name of up to 120 characters.");

        var availability = await CheckSubdomainAsync(request.Subdomain, ct);
        if (!availability.Available) return (null, availability.Reason);

        var store = new Store(request.Name, availability.Subdomain, clock.GetUtcNow());
        db.Stores.Add(store);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Lost a race with another sign-up for the same address.
            return (null, "That address is already taken.");
        }

        await ForgetAsync(store, ct); // a visit before sign-up may have cached "no store here"
        return (ToInfo(store), null);
    }

    public async Task<StoreInfo?> FindAsync(Guid id, CancellationToken ct = default)
    {
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        return store is null ? null : ToInfo(store);
    }

    public async Task<IReadOnlyList<StoreInfo>> FindManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return [];
        var stores = await db.Stores.AsNoTracking().Where(s => ids.Contains(s.Id)).OrderBy(s => s.Name).ToListAsync(ct);
        return stores.Select(ToInfo).ToList();
    }

    /// <summary>Saves the merchant's look. Theme name and settings must already be validated (Themes module).</summary>
    public async Task<StoreInfo?> ChooseThemeAsync(Guid id, string themeName, IReadOnlyDictionary<string, string> settings, CancellationToken ct = default)
    {
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (store is null) return null;
        store.ChooseTheme(themeName, settings, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await ForgetAsync(store, ct);
        return ToInfo(store);
    }

    /// <summary>Opens the store to shoppers and publishes <see cref="StoreWentLive"/> (same transaction).</summary>
    public async Task<(StoreInfo? Store, string? Error)> GoLiveAsync(Guid id, CancellationToken ct = default)
    {
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (store is null) return (null, "Store not found.");
        if (!store.GoLive(clock.GetUtcNow())) return (null, $"The store is {store.Status.ToString().ToLowerInvariant()}, so it can't go live.");

        db.Enqueue(new StoreWentLive(store.Id, store.Name, store.Subdomain, store.CreatedAt, store.WentLiveAt!.Value), clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await ForgetAsync(store, ct);
        return (ToInfo(store), null);
    }

    /// <summary>Undo for a store whose owner membership could not be saved during onboarding.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct = default) =>
        await db.Stores.Where(s => s.Id == id).ExecuteDeleteAsync(ct);

    /// <summary>Drops cached host lookups for this store on every instance.</summary>
    private async Task ForgetAsync(Store store, CancellationToken ct)
    {
        await cache.InvalidateAsync(StoreResolver.CacheKey($"{store.Subdomain}.{options.Value.RootDomain}"), ct);
        if (store.CustomDomain is not null) await cache.InvalidateAsync(StoreResolver.CacheKey(store.CustomDomain), ct);
    }

    internal static StoreInfo ToInfo(Store s) =>
        new(s.Id, s.Name, s.Subdomain, s.ThemeName, s.ThemeSettings, s.ThemeChosenAt is not null,
            s.Currency, s.Status.ToString(), s.CreatedAt, s.WentLiveAt);
}
