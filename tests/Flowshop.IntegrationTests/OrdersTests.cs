using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Orders.Application;
using Flowshop.Modules.Orders.Contracts;
using Flowshop.Modules.Orders.Domain;
using Flowshop.Modules.Payments.Gateways;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Flowshop.IntegrationTests;

/// <summary>Phase 4 on the Platform API: payment webhooks, the merchant's order screen, business details.</summary>
public class OrdersTests(FlowshopApiFactory factory) : IClassFixture<FlowshopApiFactory>
{
    private const string Password = "correct-horse-battery";

    [Fact]
    public async Task A_signed_payfast_itn_pays_the_order_once_and_the_merchant_sees_it()
    {
        var owner = await SignedInClient();
        var store = await CreateStore(owner);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(ForStore(HttpMethod.Put, "/api/payments/methods/PayFast", store,
            new { fields = new Dictionary<string, string> { ["merchant_id"] = "10000100", ["merchant_key"] = "46f0cd694581a", ["passphrase"] = "jt7NOE43FZPn" } }))).StatusCode);
        var order = await PlaceOrder(store, "PayFast");

        var anonymous = factory.CreateClient();
        var url = $"/api/webhooks/payfast/{store:N}";
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync(url, Form(Itn(order, "1.00", "wrong-passphrase")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.PostAsync(url, Form(Itn(order, "1099.00")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.PostAsync(url, Form(Itn(order, "1099.00")))).StatusCode); // PayFast retries
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.PostAsync($"/api/webhooks/payfast/{Guid.NewGuid():N}", Form(Itn(order, "1099.00")))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.PostAsync($"/api/webhooks/bitcoin/{store:N}", Form(""))).StatusCode);

        var list = await (await owner.SendAsync(ForStore(HttpMethod.Get, "/api/orders", store))).Content.ReadFromJsonAsync<JsonElement>();
        var row = Assert.Single(list.EnumerateArray());
        Assert.Equal("Paid", row.GetProperty("status").GetString());
        Assert.Equal(OrderService.FirstOrderNumber, row.GetProperty("number").GetInt32());

        var detail = await (await owner.SendAsync(ForStore(HttpMethod.Get, $"/api/orders/{order.Id}", store))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("1089250", detail.GetProperty("paymentReference").GetString());

        // Sending it, with a tracking number.
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendAsync(ForStore(HttpMethod.Post, $"/api/orders/{order.Id}/fulfil", store,
            new { trackingNumber = "TCG1", trackingUrl = "javascript:alert(1)" }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(ForStore(HttpMethod.Post, $"/api/orders/{order.Id}/fulfil", store,
            new { trackingNumber = "TCG1", trackingUrl = "https://track.example/TCG1" }))).StatusCode);

        var invoice = await owner.SendAsync(ForStore(HttpMethod.Get, $"/api/orders/{order.Id}/invoice", store));
        Assert.Equal(HttpStatusCode.OK, invoice.StatusCode);
        Assert.Contains("INV-1001", await invoice.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Strangers_cannot_see_or_change_a_stores_orders()
    {
        var owner = await SignedInClient();
        var store = await CreateStore(owner);
        var order = await PlaceOrder(store, "BankTransfer");
        var stranger = await SignedInClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.SendAsync(ForStore(HttpMethod.Get, "/api/orders", store))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.SendAsync(ForStore(HttpMethod.Post, $"/api/orders/{order.Id}/mark-paid", store))).StatusCode);

        // The stranger's own store can't reach it by id either.
        var theirs = await CreateStore(stranger);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.SendAsync(ForStore(HttpMethod.Get, $"/api/orders/{order.Id}", theirs))).StatusCode);

        // The owner confirms the EFT, then cancelling a paid order is still allowed (refund case) once.
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(ForStore(HttpMethod.Post, $"/api/orders/{order.Id}/mark-paid", store))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendAsync(ForStore(HttpMethod.Post, $"/api/orders/{order.Id}/mark-paid", store))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(ForStore(HttpMethod.Post, $"/api/orders/{order.Id}/cancel", store, new { reason = "Out of stock" }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendAsync(ForStore(HttpMethod.Post, $"/api/orders/{order.Id}/cancel", store, new { reason = "again" }))).StatusCode);
    }

    [Fact]
    public async Task Business_details_are_validated_for_tax_invoices()
    {
        var owner = await SignedInClient();
        var store = await CreateStore(owner);

        var bad = await owner.SendAsync(ForStore(HttpMethod.Put, "/api/store/details", store, new { vatNumber = "123", email = "nope" }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problems = await bad.Content.ReadAsStringAsync();
        Assert.Contains("10 digits", problems);
        Assert.Contains("email", problems);

        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(ForStore(HttpMethod.Put, "/api/store/details", store,
            new { legalName = "Mpho Trading (Pty) Ltd", vatNumber = "4123 456 789", address = "5 Long St\nCape Town 8001", email = "shop@mpho.co.za" }))).StatusCode);
        var saved = await (await owner.SendAsync(ForStore(HttpMethod.Get, "/api/store/details", store))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("4123456789", saved.GetProperty("vatNumber").GetString());
    }

    // ---- helpers

    private async Task<OrderDto> PlaceOrder(Guid store, string provider)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetTenant(store);
        return await scope.ServiceProvider.GetRequiredService<OrderService>().CreateAsync(new NewOrder(
            "thandi@example.co.za", "0821234567", "Thandi", "Nkosi", null, DeliveryType.Courier, "Courier", "2-4 days",
            new AddressDto("1 Main Rd", null, null, "Johannesburg", "Gauteng", "2196"), null,
            [new OrderLineDto(Guid.NewGuid(), Guid.NewGuid(), "Linen Dress", null, null, null, 100_000, 1, 100_000)], 9_900,
            new SellerDto("Test Store", null, null, null, null, null), provider, true, TimeSpan.FromHours(1)));
    }

    private static string Itn(OrderDto order, string amount, string passphrase = "jt7NOE43FZPn")
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("m_payment_id", order.Id.ToString("N")), new("pf_payment_id", "1089250"), new("payment_status", "COMPLETE"),
            new("item_name", $"Order {order.Number}"), new("amount_gross", amount), new("merchant_id", "10000100"),
        };
        fields.Add(new("signature", PayFastGateway.Signature(fields, passphrase, includeEmpty: true)));
        return PayFastGateway.ParamString(fields, includeEmpty: true);
    }

    private static StringContent Form(string body) => new(body, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");

    private async Task<HttpClient> SignedInClient()
    {
        var email = $"user-{Guid.NewGuid():N}@example.com";
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        Assert.True((await client.PostAsJsonAsync("/api/auth/register", new { email, password = Password })).IsSuccessStatusCode);
        Assert.True((await client.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email, password = Password })).IsSuccessStatusCode);
        return client;
    }

    private static async Task<Guid> CreateStore(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/stores", new { name = "Test Store", subdomain = $"s{Guid.NewGuid():N}"[..20] });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static HttpRequestMessage ForStore(HttpMethod method, string url, Guid storeId, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-Flowshop-Store", storeId.ToString());
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }
}
