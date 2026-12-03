using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Flowshop.IntegrationTests;

public class AuthAndStoreAccessTests(FlowshopApiFactory factory) : IClassFixture<FlowshopApiFactory>
{
    private const string Password = "correct-horse-battery";
    private const string StoreHeader = "X-Flowshop-Store";

    [Fact]
    public async Task Anonymous_requests_are_rejected()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/stores", new { name = "X", subdomain = UniqueSubdomain() })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/catalog/products")).StatusCode);
    }

    [Fact]
    public async Task Subdomain_availability_is_public()
    {
        var response = await factory.CreateClient().GetFromJsonAsync<JsonElement>($"/api/stores/availability/{UniqueSubdomain()}");
        Assert.True(response.GetProperty("available").GetBoolean());
    }

    [Fact]
    public async Task Owner_can_create_a_store_and_manage_its_products()
    {
        var owner = await SignedInClient(UniqueEmail());
        var storeId = await CreateStore(owner);

        var me = await owner.GetFromJsonAsync<JsonElement>("/api/me");
        var membership = Assert.Single(me.GetProperty("memberships").EnumerateArray());
        Assert.Equal(storeId, membership.GetProperty("storeId").GetGuid());
        Assert.Equal("Owner", membership.GetProperty("role").GetString());

        var mine = await owner.GetFromJsonAsync<JsonElement>("/api/stores/mine");
        Assert.Equal(storeId, Assert.Single(mine.EnumerateArray()).GetProperty("id").GetGuid());

        var created = await owner.SendAsync(ForStore(HttpMethod.Post, "/api/catalog/products", storeId,
            new { title = "Veldskoen", priceCents = 79_900 }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var products = await (await owner.SendAsync(ForStore(HttpMethod.Get, "/api/catalog/products", storeId)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Veldskoen", Assert.Single(products.EnumerateArray()).GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_merchant_cannot_touch_a_store_they_do_not_belong_to()
    {
        var owner = await SignedInClient(UniqueEmail());
        var storeId = await CreateStore(owner);
        var stranger = await SignedInClient(UniqueEmail());

        Assert.Equal(HttpStatusCode.Forbidden,
            (await stranger.SendAsync(ForStore(HttpMethod.Get, "/api/catalog/products", storeId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await stranger.SendAsync(ForStore(HttpMethod.Post, "/api/catalog/products", storeId, new { title = "Hack", priceCents = 1 }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await stranger.SendAsync(ForStore(HttpMethod.Get, "/api/team/members", storeId))).StatusCode);
    }

    [Fact]
    public async Task Store_endpoints_need_the_store_header()
    {
        var owner = await SignedInClient(UniqueEmail());
        await CreateStore(owner);

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/catalog/products")).StatusCode);

        var junk = new HttpRequestMessage(HttpMethod.Get, "/api/catalog/products");
        junk.Headers.Add(StoreHeader, "not-a-guid");
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendAsync(junk)).StatusCode);
    }

    [Fact]
    public async Task Invited_staff_can_join_and_work_but_not_invite()
    {
        var owner = await SignedInClient(UniqueEmail());
        var storeId = await CreateStore(owner);
        var staffEmail = UniqueEmail();

        var invite = await owner.SendAsync(ForStore(HttpMethod.Post, "/api/team/invitations", storeId,
            new { email = staffEmail, role = "Staff" }));
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var token = TokenFrom(await invite.Content.ReadFromJsonAsync<JsonElement>());

        var staff = await SignedInClient(staffEmail);
        var accepted = await staff.PostAsJsonAsync("/api/invitations/accept", new { token });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        // Staff can do day-to-day work...
        Assert.Equal(HttpStatusCode.Created, (await staff.SendAsync(ForStore(HttpMethod.Post, "/api/catalog/products", storeId,
            new { title = "Beaded Key Ring", priceCents = 12_000 }))).StatusCode);
        // ...but can't invite people.
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.SendAsync(ForStore(HttpMethod.Post, "/api/team/invitations", storeId,
            new { email = UniqueEmail(), role = "Staff" }))).StatusCode);

        var members = await (await owner.SendAsync(ForStore(HttpMethod.Get, "/api/team/members", storeId)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, members.GetArrayLength());

        // The link is single-use.
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync("/api/invitations/accept", new { token })).StatusCode);
    }

    [Fact]
    public async Task An_invitation_only_works_for_the_invited_email()
    {
        var owner = await SignedInClient(UniqueEmail());
        var storeId = await CreateStore(owner);
        var invite = await owner.SendAsync(ForStore(HttpMethod.Post, "/api/team/invitations", storeId,
            new { email = UniqueEmail(), role = "Admin" }));
        var token = TokenFrom(await invite.Content.ReadFromJsonAsync<JsonElement>());

        var someoneElse = await SignedInClient(UniqueEmail());
        Assert.Equal(HttpStatusCode.Forbidden, (await someoneElse.PostAsJsonAsync("/api/invitations/accept", new { token })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await someoneElse.SendAsync(ForStore(HttpMethod.Get, "/api/catalog/products", storeId))).StatusCode);
    }

    [Fact]
    public async Task The_last_owner_cannot_be_removed()
    {
        var owner = await SignedInClient(UniqueEmail());
        var storeId = await CreateStore(owner);
        var me = await owner.GetFromJsonAsync<JsonElement>("/api/me");

        var response = await owner.SendAsync(ForStore(HttpMethod.Delete, $"/api/team/members/{me.GetProperty("id").GetGuid()}", storeId));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        var client = await SignedInClient(UniqueEmail());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    // ---- helpers ----

    private async Task<HttpClient> SignedInClient(string email)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var register = await client.PostAsJsonAsync("/api/auth/register", new { email, password = Password });
        Assert.True(register.IsSuccessStatusCode, await register.Content.ReadAsStringAsync());
        var login = await client.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email, password = Password });
        Assert.True(login.IsSuccessStatusCode, await login.Content.ReadAsStringAsync());
        return client;
    }

    private static async Task<Guid> CreateStore(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/stores", new { name = "Test Store", subdomain = UniqueSubdomain() });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static HttpRequestMessage ForStore(HttpMethod method, string url, Guid storeId, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add(StoreHeader, storeId.ToString());
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private static string TokenFrom(JsonElement invitation)
    {
        var url = new Uri(invitation.GetProperty("inviteUrl").GetString()!);
        return Uri.UnescapeDataString(url.Query.Split("token=")[1]);
    }

    private static string UniqueEmail() => $"user-{Guid.NewGuid():N}@example.com";
    private static string UniqueSubdomain() => $"s{Guid.NewGuid():N}"[..20];
}
