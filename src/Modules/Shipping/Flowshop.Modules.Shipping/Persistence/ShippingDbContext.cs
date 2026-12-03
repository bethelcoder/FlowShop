using Flowshop.BuildingBlocks.Persistence;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Shipping.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Shipping.Persistence;

/// <summary>Tenant-owned: EF filter + TenantId stamping here, Postgres row-level security in the migration.</summary>
public sealed class ShippingDbContext(DbContextOptions<ShippingDbContext> options, ITenantContext tenant)
    : TenantDbContext(options, tenant)
{
    public const string Schema = "shipping";

    public DbSet<DeliveryMethod> DeliveryMethods => Set<DeliveryMethod>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<DeliveryMethod>(m =>
        {
            m.ToTable("delivery_methods");
            m.HasKey(x => x.Id);
            m.HasIndex(x => x.TenantId);
            m.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            m.Property(x => x.Name).HasMaxLength(80).IsRequired();
            m.Property(x => x.Estimate).HasMaxLength(60);
            m.Property(x => x.CollectionAddress).HasMaxLength(300);
            m.HasQueryFilter(x => x.TenantId == CurrentTenantId);
        });
    }
}
