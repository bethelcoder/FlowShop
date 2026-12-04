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
    public DbSet<ShippingSettings> Settings => Set<ShippingSettings>();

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
            m.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
            m.HasQueryFilter(x => x.TenantId == CurrentTenantId);
        });
        modelBuilder.Entity<ShippingSettings>(s =>
        {
            s.ToTable("settings");
            s.HasKey(x => x.Id);
            s.HasIndex(x => x.TenantId).IsUnique();
            s.Property(x => x.BobGoKeyProtected).HasMaxLength(2000);
            s.Property(x => x.BobGoKeyHint).HasMaxLength(20);
            s.Property(x => x.ShipFromCompany).HasMaxLength(100);
            s.Property(x => x.ShipFromStreet).HasMaxLength(120);
            s.Property(x => x.ShipFromSuburb).HasMaxLength(80);
            s.Property(x => x.ShipFromCity).HasMaxLength(80);
            s.Property(x => x.ShipFromProvince).HasMaxLength(40);
            s.Property(x => x.ShipFromPostalCode).HasMaxLength(10);
            s.Property(x => x.PargoMapToken).HasMaxLength(200);
            s.HasQueryFilter(x => x.TenantId == CurrentTenantId);
        });
    }
}
