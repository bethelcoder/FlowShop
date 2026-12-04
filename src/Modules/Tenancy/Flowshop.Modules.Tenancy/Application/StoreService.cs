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

    /// <summary>Legal name, VAT number, address and contact details for invoices.</summary>
    public async Task<(StoreInfo? Store, IReadOnlyList<string> Errors)> UpdateBusinessDetailsAsync(Guid id, BusinessDetails details, CancellationToken ct = default)
    {
        static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        var legal = Clean(details.LegalName);
        var vat = Clean(details.VatNumber)?.Replace(" ", "");
        var address = Clean(details.Address);
        var email = Clean(details.Email);
        var phone = Clean(details.Phone);

        var errors = new List<string>();
        if (legal?.Length > 150) errors.Add("Keep the registered business name under 150 characters.");
        if (vat is not null && !System.Text.RegularExpressions.Regex.IsMatch(vat, @"^4\d{9}$"))
            errors.Add("A South African VAT number has 10 digits and starts with 4.");
        if (vat is not null && address is null) errors.Add("Tax invoices need your business address.");
        if (address?.Length > 400) errors.Add("Keep the address under 400 characters.");
        if (email is not null && (email.Length > 254 || !System.Net.Mail.MailAddress.TryCreate(email, out _))) errors.Add("That email address doesn't look right.");
        if (phone is not null && !System.Text.RegularExpressions.Regex.IsMatch(phone, @"^\+?[0-9 ()-]{9,20}$")) errors.Add("That phone number doesn't look right.");
        if (errors.Count > 0) return (null, errors);

        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (store is null) return (null, ["Store not found."]);
        store.UpdateBusinessDetails(legal, vat, address, email, phone);
        await db.SaveChangesAsync(ct);
        await ForgetAsync(store, ct);
        return (ToInfo(store), []);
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
            s.Currency, s.Status.ToString(), s.CreatedAt, s.WentLiveAt,
            new BusinessDetails(s.LegalName, s.VatNumber, s.BusinessAddress, s.ContactEmail, s.ContactPhone),
            s.CustomDomain);
}
