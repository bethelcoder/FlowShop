using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Identity.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Identity.Persistence;

/// <summary>Merchant accounts (ASP.NET Core Identity), store memberships and invitations.</summary>
public sealed class FlowshopIdentityDbContext(DbContextOptions<FlowshopIdentityDbContext> options)
    : IdentityDbContext<MerchantUser, IdentityRole<Guid>, Guid>(options)
{
    public const string Schema = "identity";

    public DbSet<StoreMembership> Memberships => Set<StoreMembership>();
    public DbSet<StoreInvitation> Invitations => Set<StoreInvitation>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(Schema);
        builder.AddOutbox(); // emails (invitations, password resets) are queued here

        builder.Entity<StoreMembership>(m =>
        {
            m.ToTable("store_memberships");
            m.HasKey(x => x.Id);
            m.HasIndex(x => new { x.StoreId, x.UserId }).IsUnique();
            m.HasIndex(x => x.UserId);
            m.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            m.HasOne<MerchantUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StoreInvitation>(i =>
        {
            i.ToTable("store_invitations");
            i.HasKey(x => x.Id);
            i.Property(x => x.Email).HasMaxLength(256).IsRequired();
            i.Property(x => x.NormalizedEmail).HasMaxLength(256).IsRequired();
            i.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            i.HasIndex(x => x.TokenHash).IsUnique();
            i.HasIndex(x => new { x.StoreId, x.NormalizedEmail });
            i.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
        });
    }
}
