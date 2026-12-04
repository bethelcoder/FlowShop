using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Persistence;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Catalog.Persistence;

/// <summary>
/// Tenant-owned data. Two layers keep stores apart:
/// 1. an EF query filter on TenantId (and TenantId stamped on insert), and
/// 2. Postgres row-level security on every table (see the migrations), fed by TenantSessionInterceptor.
/// </summary>
public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options, ITenantContext tenant)
    : TenantDbContext(options, tenant)
{
    public const string Schema = "catalog";

    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> Variants => Set<ProductVariant>();
    public DbSet<Collection> Collections => Set<Collection>();
    public DbSet<CollectionProduct> CollectionProducts => Set<CollectionProduct>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutbox(); // imported product photos are copied in the background

        modelBuilder.Entity<Product>(product =>
        {
            product.ToTable("products");
            product.HasKey(p => p.Id);
            product.Property(p => p.Title).HasMaxLength(200).IsRequired();
            product.Property(p => p.Handle).HasMaxLength(100).IsRequired();
            product.HasIndex(p => new { p.TenantId, p.Handle }).IsUnique();
            product.HasIndex(p => new { p.TenantId, p.Status, p.CreatedAt });
            product.Property(p => p.Description).HasMaxLength(10_000);
            product.Property(p => p.ImageUrl).HasMaxLength(2048);
            product.Property(p => p.Status).HasConversion<string>().HasMaxLength(20).HasDefaultValue(ProductStatus.Active).HasSentinel((ProductStatus)(-1));
            product.Property(p => p.SeoTitle).HasMaxLength(70);
            product.Property(p => p.SeoDescription).HasMaxLength(320);
            // Small, always-loaded-together lists: stored as jsonb on the product row.
            product.OwnsMany(p => p.Images, images => images.ToJson("images"));
            product.OwnsMany(p => p.Options, options => options.ToJson("options"));
            product.HasMany(p => p.Variants).WithOne().HasForeignKey(v => v.ProductId).OnDelete(DeleteBehavior.Cascade);
            product.HasQueryFilter(p => p.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<ProductVariant>(variant =>
        {
            variant.ToTable("variants");
            variant.HasKey(v => v.Id);
            variant.Property(v => v.Option1).HasMaxLength(60);
            variant.Property(v => v.Option2).HasMaxLength(60);
            variant.Property(v => v.Option3).HasMaxLength(60);
            variant.Property(v => v.Sku).HasMaxLength(64);
            variant.Ignore(v => v.Title);
            variant.Ignore(v => v.Available);
            variant.HasIndex(v => new { v.TenantId, v.ProductId, v.Position });
            variant.HasIndex(v => new { v.TenantId, v.Sku });
            variant.HasQueryFilter(v => v.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<Collection>(collection =>
        {
            collection.ToTable("collections");
            collection.HasKey(c => c.Id);
            collection.Property(c => c.Title).HasMaxLength(200).IsRequired();
            collection.Property(c => c.Handle).HasMaxLength(100).IsRequired();
            collection.HasIndex(c => new { c.TenantId, c.Handle }).IsUnique();
            collection.Property(c => c.Description).HasMaxLength(5_000);
            collection.Property(c => c.ImageUrl).HasMaxLength(2048);
            collection.Property(c => c.SeoTitle).HasMaxLength(70);
            collection.Property(c => c.SeoDescription).HasMaxLength(320);
            collection.HasMany(c => c.Products).WithOne().HasForeignKey(cp => cp.CollectionId).OnDelete(DeleteBehavior.Cascade);
            collection.HasQueryFilter(c => c.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<CollectionProduct>(link =>
        {
            link.ToTable("collection_products");
            link.HasKey(cp => new { cp.CollectionId, cp.ProductId });
            link.HasOne<Product>().WithMany().HasForeignKey(cp => cp.ProductId).OnDelete(DeleteBehavior.Cascade);
            link.HasIndex(cp => new { cp.TenantId, cp.ProductId });
            link.HasQueryFilter(cp => cp.TenantId == CurrentTenantId);
        });
    }
}
