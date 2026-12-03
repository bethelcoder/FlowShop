using Flowshop.BuildingBlocks.Persistence;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Catalog.Persistence;

/// <summary>
/// Tenant-owned data. Two layers keep stores apart:
/// 1. an EF query filter on TenantId (and TenantId stamped on insert), and
/// 2. Postgres row-level security (see the InitialCatalog migration), fed by TenantSessionInterceptor.
/// </summary>
public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options, ITenantContext tenant)
    : TenantDbContext(options, tenant)
{
    public const string Schema = "catalog";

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
}
