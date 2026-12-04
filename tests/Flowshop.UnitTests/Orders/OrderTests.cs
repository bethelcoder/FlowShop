using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Orders.Application;
using Flowshop.Modules.Orders.Contracts;
using Flowshop.Modules.Orders.Domain;
using Flowshop.Modules.Orders.Persistence;
using Flowshop.Storefront.Host;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace Flowshop.UnitTests.Orders;

public class VatAndInvoiceTests
{
    [Theory]
    [InlineData(11_500, 1_500)]
    [InlineData(100, 13)]
    [InlineData(0, 0)]
    [InlineData(129_900, 16_943)]
    public void Vat_is_the_included_fifteen_percent(long total, long vat) => Assert.Equal(vat, Vat.IncludedIn(total));

    private static OrderDto Order(string? vatNumber, string title = "Shweshwe Dress") => new(Guid.NewGuid(), 1001, OrderStatus.Paid, "tok",
        "thandi@example.co.za", "0821234567", "Thandi", "Nkosi", null, DeliveryType.Courier, "Courier Guy", "2-4 days",
        new AddressDto("1 Main Rd", null, "Rosebank", "Johannesburg", "Gauteng", "2196"), null,
        [new OrderLineDto(Guid.NewGuid(), Guid.NewGuid(), title, "M", "SKU-1", null, 50_000, 2, 100_000)],
        100_000, 9_900, 109_900, vatNumber is null ? 0 : Vat.IncludedIn(109_900),
        new SellerDto("Mpho's", "Mpho Trading (Pty) Ltd", vatNumber, "5 Long St\nCape Town", "shop@mpho.co.za", null),
        "PayFast", false, "1089250", null, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null, null);

    [Fact]
    public void Vat_registered_sellers_get_a_tax_invoice()
    {
        var html = InvoiceRenderer.Render(Order("4123456789"));
        Assert.Contains("Tax Invoice", html);
        Assert.Contains("VAT no. 4123456789", html);
        Assert.Contains("R1,099.00", html);
        Assert.Contains("R143.35", html); // 109 900 × 15/115
    }

    [Fact]
    public void Other_sellers_get_a_plain_invoice_and_text_is_encoded()
    {
        var html = InvoiceRenderer.Render(Order(null, "<script>alert(1)</script>"));
        Assert.DoesNotContain("Tax Invoice", html);
        Assert.Contains("not registered for VAT", html);
        Assert.DoesNotContain("<script>alert", html);
        Assert.Contains("&lt;script&gt;", html);
    }
}

public class CheckoutHelperTests
{
    [Theory]
    [InlineData("thandi@example.co.za", true)]
    [InlineData("a@b.c", true)]
    [InlineData("no-at.example.com", false)]
    [InlineData("two@@example.com", false)]
    [InlineData("space @example.com", false)]
    [InlineData("x@nodot", false)]
    public void Checks_emails(string email, bool ok) => Assert.Equal(ok, Checkout.IsEmail(email));

    [Theory]
    [InlineData("082 123 4567", "0821234567")]
    [InlineData("+27 82 123 4567", "0821234567")]
    [InlineData("27821234567", "0821234567")]
    [InlineData("+44 20 7946 0958", "+442079460958")]
    [InlineData("1234", null)]
    [InlineData("821234567", null)]
    public void Normalises_phone_numbers(string input, string? expected) => Assert.Equal(expected, Checkout.NormalisePhone(input));
}

public class CartAndOrderServiceTests
{
    private readonly string _database = Guid.NewGuid().ToString();
    private readonly Guid _store = Guid.NewGuid();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.Parse("2026-12-04T10:00:00Z"));

    private OrdersDbContext Db(Guid? store = null)
    {
        var tenant = new TenantContext();
        tenant.SetTenant(store ?? _store);
        return new OrdersDbContext(new DbContextOptionsBuilder<OrdersDbContext>().UseInMemoryDatabase(_database).Options, tenant);
    }

    [Fact]
    public async Task Cart_token_is_stored_only_as_a_hash_and_lines_merge()
    {
        var variant = Guid.NewGuid();
        var (token, _, _) = await new CartService(Db(), _clock).AddAsync(null, variant, 2);
        var (same, lines, error) = await new CartService(Db(), _clock).AddAsync(token, variant, 3);

        Assert.Equal(token, same);
        Assert.Null(error);
        Assert.Equal([new CartLineDto(variant, 5)], lines);
        Assert.False(await Db().Carts.AnyAsync(c => c.TokenHash == token));
        Assert.True(await Db().Carts.AnyAsync(c => c.TokenHash == CartService.Hash(token)));
        // Another store can't read this cart even with the token.
        Assert.Empty(await new CartService(Db(Guid.NewGuid()), _clock).GetLinesAsync(token));
    }

    [Fact]
    public async Task Quantity_zero_removes_and_quantities_are_capped()
    {
        var variant = Guid.NewGuid();
        var (token, _, _) = await new CartService(Db(), _clock).AddAsync(null, variant, 500);
        Assert.Equal(CartService.MaxQuantity, (await new CartService(Db(), _clock).GetLinesAsync(token)).Single().Quantity);
        Assert.Empty(await new CartService(Db(), _clock).SetQuantityAsync(token, variant, 0));
    }

    private NewOrder NewOrder(string provider = "PayFast", string? vat = "4123456789") => new("thandi@example.co.za", "0821234567", "Thandi", "Nkosi", null,
        DeliveryType.Courier, "Courier", null, new AddressDto("1 Main Rd", null, null, "Johannesburg", "Gauteng", "2196"), null,
        [new OrderLineDto(Guid.NewGuid(), Guid.NewGuid(), "Dress", null, null, null, 50_000, 2, 100_000)], 9_900,
        new SellerDto("Mpho's", null, vat, "Cape Town", null, null), provider, true, TimeSpan.FromHours(1));

    private OrderService Orders()
    {
        var db = Db();
        var tenant = new TenantContext();
        tenant.SetTenant(_store);
        return new OrderService(db, tenant, _clock);
    }

    [Fact]
    public async Task Orders_are_numbered_per_store_and_totals_include_vat()
    {
        var first = await Orders().CreateAsync(NewOrder());
        var second = await Orders().CreateAsync(NewOrder(vat: null));

        Assert.Equal(OrderService.FirstOrderNumber, first.Number);
        Assert.Equal(OrderService.FirstOrderNumber + 1, second.Number);
        Assert.Equal(109_900, first.TotalCents);
        Assert.Equal(Vat.IncludedIn(109_900), first.VatCents);
        Assert.Equal(0, second.VatCents);
        Assert.Equal(OrderStatus.AwaitingPayment, first.Status);
        Assert.True(first.AccessToken.Length >= 32);
        Assert.Equal(_clock.GetUtcNow().AddHours(1), first.PaymentDueAt);
    }

    [Fact]
    public async Task Payments_are_recorded_once_and_must_match_the_total()
    {
        var order = await Orders().CreateAsync(NewOrder());

        Assert.Equal(PaymentRecordResult.AmountMismatch, await Orders().RecordPaymentAsync(order.Id, "PayFast", "pf-1", 100, null));
        Assert.NotNull((await Orders().GetAsync(order.Id))!.Attention);
        Assert.Equal(PaymentRecordResult.OrderNotFound, await Orders().RecordPaymentAsync(order.Id, "Yoco", "y-1", 109_900, null));
        Assert.Equal(PaymentRecordResult.Accepted, await Orders().RecordPaymentAsync(order.Id, "PayFast", "pf-2", 109_900, "1089250"));
        Assert.Equal(PaymentRecordResult.Duplicate, await Orders().RecordPaymentAsync(order.Id, "PayFast", "pf-2", 109_900, "1089250"));

        var paid = (await Orders().GetAsync(order.Id))!;
        Assert.Equal(OrderStatus.Paid, paid.Status);
        Assert.Equal("1089250", paid.PaymentReference);
    }

    [Fact]
    public async Task Unpaid_orders_expire_and_release_stock_once()
    {
        var order = await Orders().CreateAsync(NewOrder());
        Assert.Empty(await Orders().ExpireIfUnpaidAsync(order.Id)); // window still open

        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Single(await Orders().ExpireIfUnpaidAsync(order.Id));
        Assert.Empty(await Orders().ExpireIfUnpaidAsync(order.Id));
        Assert.Equal(OrderStatus.Cancelled, (await Orders().GetAsync(order.Id))!.Status);

        // A late payment is still recorded, but flagged for the merchant.
        Assert.Equal(PaymentRecordResult.Accepted, await Orders().RecordPaymentAsync(order.Id, "PayFast", "late", 109_900, null));
        Assert.NotNull((await Orders().GetAsync(order.Id))!.Attention);
    }

    [Fact]
    public async Task Only_paid_orders_can_be_sent_and_sent_orders_cannot_be_cancelled()
    {
        var order = await Orders().CreateAsync(NewOrder("BankTransfer"));
        Assert.NotNull((await Orders().FulfilAsync(order.Id, new FulfilOrderRequest("TCG123", null))).Error);
        Assert.Null((await Orders().MarkPaidAsync(order.Id)).Error);
        Assert.NotNull((await Orders().FulfilAsync(order.Id, new FulfilOrderRequest(null, "javascript:alert(1)"))).Error);
        Assert.Equal(OrderStatus.Fulfilled, (await Orders().FulfilAsync(order.Id, new FulfilOrderRequest("TCG123", "https://track.example/TCG123"))).Order!.Status);
        Assert.NotNull((await Orders().CancelAsync(order.Id, "changed mind")).Error);
    }
}
