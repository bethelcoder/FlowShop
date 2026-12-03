using Commerce.BuildingBlocks.Persistence;
using Commerce.BuildingBlocks.Tenancy;
using Commerce.Modules.Catalog.Domain;
using Microsoft.EntityFrameworkCore;

namespace Commerce.Modules.Catalog.Persistence;

/// <summary>
/// Tenant-owned data. Two layers keep stores apart:
/// 1. an EF query filter on TenantId (and TenantId stamped on insert), and
/// 2. Postgres row-level security (see the InitialCatalog migration), fed by TenantSessionInterceptor.
/// </summary>
public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options, ITenantContext tenant) : DbContext(options)
{
    public const string Schema = "catalog";

    // Evaluated per query, so the filter always uses the current request's store.
    private Guid? CurrentTenantId => tenant.TenantId;

    public DbSet<Product> Products => Set<Product>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Product>(product =>
        {
            product.ToTable("products");
            product.HasKey(p => p.Id);
            product.Property(p => p.Title).HasMaxLength(200).IsRequired();
            product.Property(p => p.Handle).HasMaxLength(100).IsRequired();
            product.HasIndex(p => new { p.TenantId, p.Handle }).IsUnique();
            product.Property(p => p.Description).HasMaxLength(10_000);
            product.Property(p => p.ImageUrl).HasMaxLength(2048);
            product.HasQueryFilter(p => p.TenantId == CurrentTenantId);
        });
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        StampTenant();
        return base.SaveChangesAsync(cancellationToken);
    }

    public override int SaveChanges()
    {
        StampTenant();
        return base.SaveChanges();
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
