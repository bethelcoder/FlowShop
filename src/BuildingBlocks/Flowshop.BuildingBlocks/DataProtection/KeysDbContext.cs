using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.BuildingBlocks.DataProtection;

/// <summary>
/// Shared ASP.NET Core Data Protection keys. Every instance of every Flowshop app reads the same keys,
/// so a sign-in cookie, a storefront preview link or an encrypted gateway credential made by one
/// instance can be read by any other. Production: also encrypt the keys at rest (Key Vault / KMS).
/// </summary>
public sealed class KeysDbContext(DbContextOptions<KeysDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    public const string Schema = "platform";

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys");
    }
}
