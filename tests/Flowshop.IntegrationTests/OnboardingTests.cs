using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Flowshop.IntegrationTests;

/// <summary>Phase 2: the setup checklist, each step's validation, and going live.</summary>
public class OnboardingTests(FlowshopApiFactory factory) : IClassFixture<FlowshopApiFactory>
{
    private const string Password = "correct-horse-battery";

    [Fact]
    public async Task A_new_store_walks_the_checklist_and_goes_live_once()
    {
        var owner = await SignedInClient();
        var store = await CreateStore(owner);

        var status = await Status(owner, store);
        Assert.Equal("Onboarding", status.GetProperty("status").GetString());
        Assert.All(status.GetProperty("steps").EnumerateArray(), s => Assert.False(s.GetProperty("done").GetBoolean()));
        Assert.False(status.GetProperty("canGoLive").GetBoolean());
        Assert.Contains("/__preview?token=", status.GetProperty("previewUrl").GetString());

        // Going live too early is refused and says what's missing.
        var early = await owner.SendAsync(ForStore(HttpMethod.Post, "/api/onboarding/go-live", store));
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
        Assert.Contains("Finish these first", await early.Content.ReadAsStringAsync());

        // 1. Look
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendAsync(ForStore(HttpMethod.Put, "/api/store/theme", store,
            new { theme = "boutique", settings = new Dictionary<string, string> { ["accent_color"] = "red; background:url(x)" } }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendAsync(ForStore(HttpMethod.Put, "/api/store/theme", store,
            new { theme = "no-such-theme" }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(ForStore(HttpMethod.Put, "/api/store/theme", store,
            new { theme = "boutique", settings = new Dictionary<string, string> { ["accent_color"] = "#112233", ["announcement"] = "Free delivery over R750" } }))).StatusCode);

        // 2. First product
        Assert.Equal(HttpStatusCode.Created, (await owner.SendAsync(ForStore(HttpMethod.Post, "/api/catalog/products", store,
            new { title = "Linen Wrap Dress", priceCents = 129_900 }))).StatusCode);

        // 3. Payments: the secret is accepted but never sent back.
        var yoco = await owner.SendAsync(ForStore(HttpMethod.Put, "/api/payments/methods/Yoco", store,
            new { fields = new Dictionary<string, string> { ["secret_key"] = "sk_test_abcdefgh12345678" } }));
        Assert.Equal(HttpStatusCode.OK, yoco.StatusCode);
        var yocoBody = await yoco.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sk_test_abcdefgh12345678", yocoBody);
        Assert.Contains("5678", yocoBody);
        Assert.True(JsonDocument.Parse(yocoBody).RootElement.GetProperty("testMode").GetBoolean());

        // 4. Delivery
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendAsync(ForStore(HttpMethod.Post, "/api/delivery/methods", store,
            new { kind = "Courier", name = "", priceCents = -1 }))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await owner.SendAsync(ForStore(HttpMethod.Post, "/api/delivery/methods", store,
            new { kind = "Courier", name = "Door to door", priceCents = 9_900, estimate = "2-4 working days" }))).StatusCode);

        status = await Status(owner, store);
        Assert.All(status.GetProperty("steps").EnumerateArray(), s => Assert.True(s.GetProperty("done").GetBoolean()));
        Assert.True(status.GetProperty("canGoLive").GetBoolean());

        var live = await owner.SendAsync(ForStore(HttpMethod.Post, "/api/onboarding/go-live", store));
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        var liveStatus = await live.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Live", liveStatus.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, liveStatus.GetProperty("wentLiveAt").ValueKind);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.SendAsync(ForStore(HttpMethod.Post, "/api/onboarding/go-live", store))).StatusCode);
    }

    [Fact]
    public async Task Other_merchants_cannot_see_or_change_a_stores_setup()
    {
        var owner = await SignedInClient();
        var store = await CreateStore(owner);
        var stranger = await SignedInClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.SendAsync(ForStore(HttpMethod.Get, "/api/onboarding", store))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.SendAsync(ForStore(HttpMethod.Post, "/api/onboarding/go-live", store))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.SendAsync(ForStore(HttpMethod.Get, "/api/payments/methods", store))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.SendAsync(ForStore(HttpMethod.Put, "/api/payments/methods/Yoco", store,
            new { fields = new Dictionary<string, string> { ["secret_key"] = "sk_test_abcdefgh12345678" } }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.SendAsync(ForStore(HttpMethod.Get, "/api/delivery/methods", store))).StatusCode);
    }

    [Fact]
    public async Task Payment_methods_belong_to_one_store()
    {
        var owner = await SignedInClient();
        var first = await CreateStore(owner);
        var second = await CreateStore(owner);

        await owner.SendAsync(ForStore(HttpMethod.Put, "/api/payments/methods/BankTransfer", first, new
        {
            fields = new Dictionary<string, string> { ["bank_name"] = "Capitec", ["account_holder"] = "First Store", ["account_number"] = "1234567890", ["branch_code"] = "470010" },
        }));

        var inFirst = await (await owner.SendAsync(ForStore(HttpMethod.Get, "/api/payments/methods", first))).Content.ReadFromJsonAsync<JsonElement>();
        var inSecond = await (await owner.SendAsync(ForStore(HttpMethod.Get, "/api/payments/methods", second))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(inFirst.EnumerateArray());
        Assert.Empty(inSecond.EnumerateArray());
    }

    [Fact]
    public async Task Product_images_must_come_from_our_own_storage()
    {
        var owner = await SignedInClient();
        var store = await CreateStore(owner);

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendAsync(ForStore(HttpMethod.Post, "/api/catalog/products", store,
            new { title = "Tracking pixel", priceCents = 100, imageUrl = "https://evil.example/pixel.png" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await owner.SendAsync(ForStore(HttpMethod.Post, "/api/catalog/products", store,
            new { title = "Real photo", priceCents = 100, imageUrl = $"{FlowshopApiFactory.StorageBaseUrl}/stores/{store:N}/images/a.png" }))).StatusCode);
    }

    [Fact]
    public async Task Fake_images_are_rejected_on_upload()
    {
        var owner = await SignedInClient();
        var store = await CreateStore(owner);

        var form = new MultipartFormDataContent { { new ByteArrayContent("<svg onload=alert(1)>"u8.ToArray()), "file", "photo.png" } };
        var request = ForStore(HttpMethod.Post, "/api/store/images", store);
        request.Content = form;
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendAsync(request)).StatusCode);
    }

    // ---- helpers ----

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

    private static async Task<JsonElement> Status(HttpClient client, Guid store)
    {
        var response = await client.SendAsync(ForStore(HttpMethod.Get, "/api/onboarding", store));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static HttpRequestMessage ForStore(HttpMethod method, string url, Guid storeId, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-Flowshop-Store", storeId.ToString());
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }
}
