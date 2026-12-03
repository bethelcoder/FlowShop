using Commerce.Modules.Tenancy.Contracts;
using Commerce.Modules.Tenancy.Domain;
using Commerce.Modules.Tenancy.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Commerce.Modules.Tenancy.Application;

public sealed class StoreService(TenancyDbContext db)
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

        var store = new Store(request.Name, availability.Subdomain);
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

        return (ToInfo(store), null);
    }

    public async Task<StoreInfo?> FindAsync(Guid id, CancellationToken ct = default)
    {
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        return store is null ? null : ToInfo(store);
    }

    internal static StoreInfo ToInfo(Store s) =>
        new(s.Id, s.Name, s.Subdomain, s.ThemeName, s.Currency, s.Status.ToString());
}
