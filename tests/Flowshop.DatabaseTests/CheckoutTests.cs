using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Orders.Application;
using Flowshop.Modules.Orders.Contracts;
using Flowshop.Modules.Orders.Domain;
using Flowshop.Modules.Orders.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Flowshop.DatabaseTests;

/// <summary>The parts of checkout where two shoppers (or two webhook deliveries) arrive at the same moment.</summary>
[Collection(DatabaseCollection.Name)]
public class CheckoutTests(PostgresFixture db)
{
    private AsyncServiceScope ScopeFor(Guid store)
    {
        var scope = db.App.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetTenant(store);
        return scope;
    }

    private async Task<Guid> TrackedVariant(Guid store, int stock)
    {
        await using var scope = ScopeFor(store);
        var (product, errors) = await scope.ServiceProvider.GetRequiredService<ProductService>().CreateAsync(
            new CreateProductRequest("Last Few Mugs " + Guid.NewGuid().ToString("N")[..6], 15_000, null, null, null, TrackInventory: true, InventoryQuantity: stock));
        Assert.True(product is not null, string.Join("; ", errors));
        return product.Variants.Single().Id;
    }

    private static NewOrder Order(string provider = "PayFast") => new("thandi@example.co.za", "0821234567", "Thandi", "Nkosi", null,
        DeliveryType.Collection, "Collect in store", null, null, "Shop 4, Main Rd", [new OrderLineDto(Guid.NewGuid(), Guid.NewGuid(), "Mug", null, null, null, 15_000, 1, 15_000)],
        0, new SellerDto("Test", null, null, null, null, null), provider, true, TimeSpan.FromHours(1));

    [Fact]
    public async Task Twenty_shoppers_racing_for_five_items_never_oversell()
    {
        var store = Guid.NewGuid();
        var variant = await TrackedVariant(store, 5);

        var attempts = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            await using var scope = ScopeFor(store);
            return (await scope.ServiceProvider.GetRequiredService<InventoryService>().ReserveAsync([new StockLine(variant, 1)])).Reserved;
        }));

        Assert.Equal(5, attempts.Count(ok => ok));
        await using var check = ScopeFor(store);
        var product = (await check.ServiceProvider.GetRequiredService<ProductService>().ListAsync()).Single();
        Assert.Equal(0, product.Inventory);
        Assert.False(product.Available);
    }

    [Fact]
    public async Task A_multi_line_reservation_is_all_or_nothing()
    {
        var store = Guid.NewGuid();
        var plenty = await TrackedVariant(store, 10);
        var scarce = await TrackedVariant(store, 1);

        await using (var scope = ScopeFor(store))
        {
            var (reserved, soldOut) = await scope.ServiceProvider.GetRequiredService<InventoryService>()
                .ReserveAsync([new StockLine(plenty, 3), new StockLine(scarce, 2)]);
            Assert.False(reserved);
            Assert.Equal(scarce, soldOut);
        }

        await using var check = ScopeFor(store);
        var stock = await check.ServiceProvider.GetRequiredService<ProductService>().GetSellableAsync([plenty, scarce]);
        Assert.Equal(10, stock.Single(v => v.VariantId == plenty).InventoryQuantity); // rolled back
        Assert.Equal(1, stock.Single(v => v.VariantId == scarce).InventoryQuantity);
    }

    [Fact]
    public async Task Order_numbers_are_unique_and_sequential_per_store_under_load()
    {
        var store = Guid.NewGuid();
        var other = Guid.NewGuid();

        var numbers = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var scope = ScopeFor(store);
            return (await scope.ServiceProvider.GetRequiredService<OrderService>().CreateAsync(Order())).Number;
        }));
        Assert.Equal(Enumerable.Range(OrderService.FirstOrderNumber, 10), numbers.Order());

        await using var otherScope = ScopeFor(other);
        Assert.Equal(OrderService.FirstOrderNumber, (await otherScope.ServiceProvider.GetRequiredService<OrderService>().CreateAsync(Order())).Number);
    }

    [Fact]
    public async Task The_same_webhook_delivered_five_times_at_once_pays_the_order_once()
    {
        var store = Guid.NewGuid();
        Guid orderId;
        await using (var scope = ScopeFor(store))
            orderId = (await scope.ServiceProvider.GetRequiredService<OrderService>().CreateAsync(Order())).Id;

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            await using var scope = ScopeFor(store);
            return await scope.ServiceProvider.GetRequiredService<OrderService>().RecordPaymentAsync(orderId, "PayFast", "pf-777", 15_000, "777");
        }));

        Assert.Single(results, r => r == PaymentRecordResult.Accepted);
        Assert.All(results, r => Assert.True(r is PaymentRecordResult.Accepted or PaymentRecordResult.Duplicate, r.ToString()));

        await using var check = ScopeFor(store);
        var orders = check.ServiceProvider.GetRequiredService<OrdersDbContext>();
        Assert.Equal(OrderStatus.Paid, (await orders.Orders.SingleAsync(o => o.Id == orderId)).Status);
        var paidMessages = (await orders.Set<OutboxMessage>().Where(m => m.Type == "orders.order-paid.v1").ToListAsync())
            .Count(m => m.Payload.Contains(orderId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, paidMessages);
    }

    [Fact]
    public async Task Another_store_cannot_see_an_order_even_without_EF_filters()
    {
        var store = Guid.NewGuid();
        string token;
        await using (var scope = ScopeFor(store))
            token = (await scope.ServiceProvider.GetRequiredService<OrderService>().CreateAsync(Order())).AccessToken;

        await using var stranger = ScopeFor(Guid.NewGuid());
        var orders = stranger.ServiceProvider.GetRequiredService<OrdersDbContext>();
        Assert.Equal(0, await orders.Orders.IgnoreQueryFilters().CountAsync(o => o.AccessToken == token));
        Assert.Null(await stranger.ServiceProvider.GetRequiredService<OrderService>().FindByTokenAsync(token));
    }
}
