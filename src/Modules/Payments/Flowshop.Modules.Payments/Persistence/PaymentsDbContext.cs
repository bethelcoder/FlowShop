using Flowshop.BuildingBlocks.Persistence;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Payments.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Payments.Persistence;

/// <summary>Tenant-owned: EF filter + TenantId stamping here, Postgres row-level security in the migration.</summary>
public sealed class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options, ITenantContext tenant)
    : TenantDbContext(options, tenant)
{
    public const string Schema = "payments";

    public DbSet<PaymentMethod> PaymentMethods => Set<PaymentMethod>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<PaymentMethod>(m =>
        {
            m.ToTable("payment_methods");
            m.HasKey(x => x.Id);
            m.HasIndex(x => new { x.TenantId, x.Provider }).IsUnique();
            m.Property(x => x.Provider).HasConversion<string>().HasMaxLength(30);
            m.Property(x => x.PublicSettings).HasColumnType("jsonb").HasConversion(JsonDictionary.Converter, JsonDictionary.Comparer);
            m.Property(x => x.SecretHints).HasColumnType("jsonb").HasConversion(JsonDictionary.Converter, JsonDictionary.Comparer);
            m.HasQueryFilter(x => x.TenantId == CurrentTenantId);
        });
    }
}
