using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Persistence;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Orders.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Orders.Persistence;

/// <summary>Carts, orders and payment events. Tenant-owned: EF filters here, Postgres row-level security in the migration.</summary>
public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options, ITenantContext tenant)
    : TenantDbContext(options, tenant)
{
    public const string Schema = "orders";

    public DbSet<Cart> Carts => Set<Cart>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderCounter> Counters => Set<OrderCounter>();
    public DbSet<PaymentEvent> PaymentEvents => Set<PaymentEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutbox();

        modelBuilder.Entity<Cart>(cart =>
        {
            cart.ToTable("carts");
            cart.HasKey(c => c.Id);
            cart.Property(c => c.TokenHash).HasMaxLength(64).IsRequired();
            cart.HasIndex(c => new { c.TenantId, c.TokenHash }).IsUnique();
            cart.HasIndex(c => c.UpdatedAt);
            cart.OwnsMany(c => c.Lines, lines => lines.ToJson("lines"));
            cart.HasQueryFilter(c => c.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<Order>(order =>
        {
            order.ToTable("orders");
            order.HasKey(o => o.Id);
            order.HasIndex(o => new { o.TenantId, o.Number }).IsUnique();
            order.HasIndex(o => new { o.TenantId, o.Status, o.CreatedAt });
            order.HasIndex(o => o.AccessToken).IsUnique();
            order.Property(o => o.AccessToken).HasMaxLength(64).IsRequired();
            order.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            order.Property(o => o.DeliveryType).HasConversion<string>().HasMaxLength(20);
            order.Property(o => o.Email).HasMaxLength(254).IsRequired();
            order.Property(o => o.Phone).HasMaxLength(20).IsRequired();
            order.Property(o => o.FirstName).HasMaxLength(100).IsRequired();
            order.Property(o => o.LastName).HasMaxLength(100).IsRequired();
            order.Property(o => o.Note).HasMaxLength(1000);
            order.Property(o => o.DeliveryName).HasMaxLength(100).IsRequired();
            order.Property(o => o.DeliveryEstimate).HasMaxLength(100);
            order.Property(o => o.PickupDetails).HasMaxLength(500);
            order.Property(o => o.PaymentProvider).HasMaxLength(30).IsRequired();
            order.Property(o => o.PaymentReference).HasMaxLength(100);
            order.HasIndex(o => new { o.TenantId, o.PaymentReference });
            order.Property(o => o.Attention).HasMaxLength(500);
            order.Property(o => o.TrackingNumber).HasMaxLength(100);
            order.Property(o => o.TrackingUrl).HasMaxLength(2048);
            order.Property(o => o.CancelReason).HasMaxLength(300);
            order.OwnsMany(o => o.Lines, lines =>
            {
                lines.ToJson("lines");
                lines.Ignore(l => l.TotalCents);
            });
            order.OwnsOne(o => o.ShippingAddress, address => address.ToJson("shipping_address"));
            order.OwnsOne(o => o.Seller, seller => seller.ToJson("seller"));
            order.HasQueryFilter(o => o.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<OrderCounter>(counter =>
        {
            counter.ToTable("order_counters");
            counter.HasKey(c => c.TenantId);
            counter.HasQueryFilter(c => c.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<PaymentEvent>(evt =>
        {
            evt.ToTable("payment_events");
            evt.HasKey(e => e.Id);
            evt.Property(e => e.Provider).HasMaxLength(30).IsRequired();
            evt.Property(e => e.ExternalId).HasMaxLength(100).IsRequired();
            evt.Property(e => e.Kind).HasMaxLength(40).IsRequired();
            evt.HasIndex(e => new { e.TenantId, e.Provider, e.ExternalId }).IsUnique();
            evt.HasIndex(e => new { e.TenantId, e.OrderId });
            evt.HasQueryFilter(e => e.TenantId == CurrentTenantId);
        });
    }
}
