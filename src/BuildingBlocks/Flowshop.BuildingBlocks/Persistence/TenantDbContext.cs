using System.Text.Json;
using Flowshop.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Flowshop.BuildingBlocks.Persistence;

/// <summary>
/// Base for module DbContexts that hold store-owned data. Layer 1 of store isolation:
/// - every <see cref="ITenantOwned"/> entity gets the current store's id on insert;
/// - changing or deleting another store's row throws;
/// - entity configurations add <c>HasQueryFilter(x => x.TenantId == CurrentTenantId)</c>.
/// Layer 2 is Postgres row-level security (each module's migration), fed by TenantSessionInterceptor.
/// </summary>
public abstract class TenantDbContext(DbContextOptions options, ITenantContext tenant) : DbContext(options)
{
    // Evaluated per query, so filters always use the current request's store.
    protected Guid? CurrentTenantId => tenant.TenantId;

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampTenant();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampTenant();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void StampTenant()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.TenantId = tenant.RequireTenantId();
            }
            else if (entry.State is EntityState.Modified or EntityState.Deleted
                     && entry.Entity.TenantId != tenant.RequireTenantId())
            {
                throw new InvalidOperationException("Refusing to change data that belongs to another store.");
            }
        }
    }
}

/// <summary>Maps Dictionary&lt;string, string&gt; to a jsonb column.</summary>
public static class JsonDictionary
{
    public static readonly ValueConverter<Dictionary<string, string>, string> Converter = new(
        v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
        v => JsonSerializer.Deserialize<Dictionary<string, string>>(v, (JsonSerializerOptions?)null) ?? new Dictionary<string, string>());

    public static readonly ValueComparer<Dictionary<string, string>> Comparer = new(
        (a, b) => a!.Count == b!.Count && !a.Except(b).Any(),
        v => v.Aggregate(0, (h, kv) => HashCode.Combine(h, kv.Key, kv.Value)),
        v => new Dictionary<string, string>(v));
}
