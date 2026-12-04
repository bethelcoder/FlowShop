using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Tenancy.Domain;
using Flowshop.BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Tenancy.Persistence;

/// <summary>
/// Stores are platform-level data (not tenant-owned), so this context has no tenant filter.
/// Each module owns its own schema and migrations history.
/// </summary>
public sealed class TenancyDbContext(DbContextOptions<TenancyDbContext> options) : DbContext(options)
{
    public const string Schema = "tenancy";

    public DbSet<Store> Stores => Set<Store>();
    public DbSet<StoreDomain> Domains => Set<StoreDomain>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutbox();

        modelBuilder.Entity<Store>(store =>
        {
            store.ToTable("stores");
            store.HasKey(s => s.Id);
            store.Property(s => s.Name).HasMaxLength(120).IsRequired();
            store.Property(s => s.Subdomain).HasMaxLength(63).IsRequired();
            store.HasIndex(s => s.Subdomain).IsUnique();
            store.Property(s => s.CustomDomain).HasMaxLength(253);
            store.HasIndex(s => s.CustomDomain).IsUnique();
            store.Property(s => s.ThemeName).HasMaxLength(64).IsRequired();
            store.Property(s => s.Currency).HasMaxLength(3).IsRequired();
            store.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
            store.Property(s => s.ThemeSettings).HasColumnType("jsonb").HasConversion(JsonDictionary.Converter, JsonDictionary.Comparer);
            store.Property(s => s.LegalName).HasMaxLength(150);
            store.Property(s => s.VatNumber).HasMaxLength(10);
            store.Property(s => s.BusinessAddress).HasMaxLength(400);
            store.Property(s => s.ContactEmail).HasMaxLength(254);
            store.Property(s => s.ContactPhone).HasMaxLength(20);
        });

        modelBuilder.Entity<StoreDomain>(domain =>
        {
            domain.ToTable("store_domains");
            domain.HasKey(d => d.Id);
            domain.Property(d => d.Hostname).HasMaxLength(253).IsRequired();
            domain.Property(d => d.VerificationToken).HasMaxLength(64).IsRequired();
            domain.Property(d => d.LastProblem).HasMaxLength(500);
            domain.HasIndex(d => new { d.StoreId, d.Hostname }).IsUnique();
            // Only one store can own a verified domain (pending claims don't block anyone).
            domain.HasIndex(d => d.Hostname).IsUnique().HasFilter("\"VerifiedAt\" IS NOT NULL");
            domain.HasOne<Store>().WithMany().HasForeignKey(d => d.StoreId).OnDelete(DeleteBehavior.Cascade);
            domain.Ignore(d => d.IsVerified);
            domain.Ignore(d => d.IsLive);
        });
    }
}
