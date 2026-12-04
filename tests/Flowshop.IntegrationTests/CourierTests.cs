using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Shipping.Application;
using Flowshop.Modules.Shipping.Contracts;
using Flowshop.Modules.Shipping.Couriers;
using Flowshop.Modules.Shipping.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Flowshop.IntegrationTests;

/// <summary>Bob Go as the tests want it: fixed rates, or a failure.</summary>
public sealed class FakeBobGo : IBobGoClient
{
    public List<BobGoRate> Rates { get; set; } = [];
    public Exception? Failure { get; set; }
    public List<(string Key, bool Sandbox, BobGoAddress From, BobGoAddress To, IReadOnlyList<BobGoItem> Items)> Calls { get; } = [];

    public Task<IReadOnlyList<BobGoRate>> CheckoutRatesAsync(string apiKey, bool sandbox, BobGoAddress from, BobGoAddress to,
        IReadOnlyList<BobGoItem> items, decimal declaredValue, CancellationToken ct)
    {
        lock (Calls) Calls.Add((apiKey, sandbox, from, to, items));
        return Failure is { } f ? Task.FromException<IReadOnlyList<BobGoRate>>(f) : Task.FromResult<IReadOnlyList<BobGoRate>>(Rates);
    }
}

public class CourierTests : IClassFixture<FlowshopApiFactory>
{
    private const string Password = "correct-horse-battery";
    private const string StoreHeader = "X-Flowshop-Store";
    private const string Key = "bobgo_live_abcdef123456";
    private readonly FakeBobGo _bobGo = new();
    private readonly WebApplicationFactory<Program> _factory;

    private static readonly object ShipFrom = new { company = "Mama's Kitchen", street = "12 Long St", suburb = "City Centre", city = "Cape Town", province = "Western Cape", postalCode = "8001" };
    private static readonly QuoteAddress Soweto = new("5 Vilakazi St", "Orlando West", "Soweto", "Gauteng", "1804");

    public CourierTests(FlowshopApiFactory factory) =>
        _factory = factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IBobGoClient>(_bobGo)));

    [Fact]
    public async Task The_bob_go_key_is_kept_secret_and_can_be_replaced_or_removed()
    {
        var (owner, storeId) = await OwnerWithStore();
        var saved = await Send(owner, HttpMethod.Put, "/api/delivery/settings", storeId,
            new { bobGoApiKey = Key, bobGoSandbox = true, shipFrom = ShipFrom, defaultWeightGrams = 750, pargoMapToken = "pargo-token-1" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var text = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Key, text);

        var settings = await (await Send(owner, HttpMethod.Get, "/api/delivery/settings", storeId)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(Key, settings.GetRawText());
        Assert.True(settings.GetProperty("bobGoConnected").GetBoolean());
        Assert.Equal("…3456", settings.GetProperty("bobGoKeyHint").GetString());
        Assert.Equal("Cape Town", settings.GetProperty("shipFrom").GetProperty("city").GetString());
        Assert.Equal(750, settings.GetProperty("defaultWeightGrams").GetInt32());

        // Saving without a key keeps the saved one.
        await Send(owner, HttpMethod.Put, "/api/delivery/settings", storeId, new { bobGoSandbox = false, shipFrom = ShipFrom, defaultWeightGrams = 750 });
        settings = await (await Send(owner, HttpMethod.Get, "/api/delivery/settings", storeId)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(settings.GetProperty("bobGoConnected").GetBoolean());

        await Send(owner, HttpMethod.Put, "/api/delivery/settings", storeId, new { disconnectBobGo = true, shipFrom = ShipFrom, defaultWeightGrams = 750 });
        settings = await (await Send(owner, HttpMethod.Get, "/api/delivery/settings", storeId)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(settings.GetProperty("bobGoConnected").GetBoolean());
    }

    [Theory]
    [InlineData("has spaces in it", 1000, "")]
    [InlineData("", 0, "")]
    [InlineData("", 1000, "8OO1")]
    public async Task Bad_settings_are_refused(string key, int weight, string postalCode)
    {
        var (owner, storeId) = await OwnerWithStore();
        var response = await Send(owner, HttpMethod.Put, "/api/delivery/settings", storeId, new
        {
            bobGoApiKey = key, defaultWeightGrams = weight,
            shipFrom = postalCode.Length == 0 ? null : new { street = "1 Main Rd", city = "Durban", province = "KwaZulu-Natal", postalCode },
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Live_prices_only_go_with_courier_delivery_and_pargo_with_pickup_points()
    {
        var (owner, storeId) = await OwnerWithStore();
        var wrong = await Send(owner, HttpMethod.Post, "/api/delivery/methods", storeId, new { kind = "PickupPoint", name = "Locker", priceCents = 6500, provider = "BobGo" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        wrong = await Send(owner, HttpMethod.Post, "/api/delivery/methods", storeId, new { kind = "Courier", name = "Door", priceCents = 9900, provider = "Pargo" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var ok = await Send(owner, HttpMethod.Post, "/api/delivery/methods", storeId, new { kind = "PickupPoint", name = "Pargo point", priceCents = 6500, provider = "Pargo" });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal("Pargo", (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("provider").GetString());
    }

    [Fact]
    public async Task Test_prices_come_from_the_stores_own_bob_go_account()
    {
        var (owner, storeId) = await OwnerWithStore();
        var notReady = await Send(owner, HttpMethod.Post, "/api/delivery/settings/test-quote", storeId, Soweto);
        Assert.Equal(HttpStatusCode.BadRequest, notReady.StatusCode);

        await Send(owner, HttpMethod.Put, "/api/delivery/settings", storeId, new { bobGoApiKey = Key, bobGoSandbox = true, shipFrom = ShipFrom, defaultWeightGrams = 750 });
        _bobGo.Rates = [new BobGoRate(1731, "Economy", 89.995m, "2-4 days", null, null, 1)];
        var response = await Send(owner, HttpMethod.Post, "/api/delivery/settings/test-quote", storeId, Soweto);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rate = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("rates")[0];
        Assert.Equal("1731", rate.GetProperty("id").GetString());
        Assert.Equal(9000, rate.GetProperty("priceCents").GetInt64()); // rands to cents, rounded

        var call = _bobGo.Calls.Last(c => c.Key == Key);
        Assert.True(call.Sandbox);
        Assert.Equal("Cape Town", call.From.City);
        Assert.Equal(0.75m, call.Items.Single().WeightKg); // the store's default weight
    }

    [Fact]
    public async Task Checkout_quotes_fall_back_to_the_flat_price_when_bob_go_fails_and_respect_free_delivery()
    {
        var (owner, storeId) = await OwnerWithStore();
        await Send(owner, HttpMethod.Put, "/api/delivery/settings", storeId, new { bobGoApiKey = Key, shipFrom = ShipFrom, defaultWeightGrams = 1000 });
        var method = new DeliveryMethodDto(Guid.NewGuid(), DeliveryKind.Courier, "Courier to your door", 9900, 100_000, "2–4 days", null, true, DeliveryProvider.BobGo);
        QuoteItem[] cart = [new("Clay mug", 15_000, 2, 350), new("Tea towel", 8_000, 1, null)];

        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetTenant(storeId);
        var quotes = scope.ServiceProvider.GetRequiredService<CourierQuoteService>();

        _bobGo.Rates = [new BobGoRate(1, "Economy", 95m, null, "2026-12-08", "2026-12-10", 1), new BobGoRate(2, "Overnight", 180m, null, null, null, 2)];
        var live = await quotes.QuoteAsync(method, Soweto, cart);
        Assert.False(live.Fallback);
        Assert.Equal([9500L, 18000L], live.Rates.Select(r => r.PriceCents));
        Assert.Equal("Arrives Tue 8 Dec – Thu 10 Dec", live.Rates[0].Estimate);
        var items = _bobGo.Calls.Last().Items;
        Assert.Equal([0.35m, 1m], items.Select(i => i.WeightKg)); // products without a weight use the default

        _bobGo.Failure = new HttpRequestException("down");
        var fallback = await quotes.QuoteAsync(method, Soweto, cart);
        Assert.True(fallback.Fallback);
        Assert.Equal(9900, Assert.Single(fallback.Rates).PriceCents);
        _bobGo.Failure = null;

        var free = await quotes.QuoteAsync(method, Soweto, [new QuoteItem("Rug", 120_000, 1, 4000)]);
        Assert.All(free.Rates, r => Assert.Equal(0, r.PriceCents));
    }

    // ---- helpers ----

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, Guid storeId, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add(StoreHeader, storeId.ToString());
        if (body is not null) request.Content = JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
        return client.SendAsync(request);
    }

    private async Task<(HttpClient Client, Guid StoreId)> OwnerWithStore()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var email = $"owner-{Guid.NewGuid():N}@example.com";
        Assert.True((await client.PostAsJsonAsync("/api/auth/register", new { email, password = Password })).IsSuccessStatusCode);
        Assert.True((await client.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email, password = Password })).IsSuccessStatusCode);
        var response = await client.PostAsJsonAsync("/api/stores", new { name = "Courier Store", subdomain = $"c{Guid.NewGuid():N}"[..20] });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (client, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }
}
