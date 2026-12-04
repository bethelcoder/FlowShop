using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flowshop.Modules.Tenancy.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Flowshop.IntegrationTests;

/// <summary>DNS answers the tests control: hostname → (TXT token seen, points at us).</summary>
public sealed class FakeDomainDns : IDomainDns
{
    public ConcurrentDictionary<string, (string? Token, bool Points)> Records { get; } = new();

    public Task<DnsFindings> CheckAsync(string hostname, string token, CancellationToken ct)
    {
        var (seen, points) = Records.GetValueOrDefault(hostname);
        var owned = seen == token;
        return Task.FromResult(new DnsFindings(owned, points, owned ? (points ? null : "not pointing") : "no TXT"));
    }
}

public class DomainTests : IClassFixture<FlowshopApiFactory>
{
    private const string Password = "correct-horse-battery";
    private const string StoreHeader = "X-Flowshop-Store";
    private readonly FakeDomainDns _dns = new();
    private readonly WebApplicationFactory<Program> _factory;

    public DomainTests(FlowshopApiFactory factory) =>
        _factory = factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IDomainDns>(_dns)));

    [Fact]
    public async Task A_verified_domain_that_points_here_becomes_the_store_address()
    {
        var (owner, storeId) = await OwnerWithStore();
        var host = UniqueHost();

        var added = await Send(owner, HttpMethod.Post, "/api/store/domains", storeId, new { hostname = $"https://{host.ToUpperInvariant()}/shop" });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var domain = await added.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(host, domain.GetProperty("hostname").GetString());
        var txt = domain.GetProperty("records").EnumerateArray().First(r => r.GetProperty("type").GetString() == "TXT");
        Assert.Equal($"_flowshop.{host}", txt.GetProperty("name").GetString());
        var token = txt.GetProperty("value").GetString()!.Replace("flowshop-verify=", "");
        var id = domain.GetProperty("id").GetGuid();

        // TXT added, but DNS doesn't point here yet: verified, not live, the address stays the subdomain.
        _dns.Records[host] = (token, false);
        var check = await (await Send(owner, HttpMethod.Post, $"/api/store/domains/{id}/check", storeId)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(check.GetProperty("verified").GetBoolean());
        Assert.False(check.GetProperty("live").GetBoolean());
        Assert.DoesNotContain(host, await StoreUrl(owner, storeId));

        _dns.Records[host] = (token, true);
        check = await (await Send(owner, HttpMethod.Post, $"/api/store/domains/{id}/check", storeId)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(check.GetProperty("live").GetBoolean());
        Assert.True(check.GetProperty("isPrimary").GetBoolean());
        Assert.Contains(host, await StoreUrl(owner, storeId));

        // DNS breaks: the store falls back to its subdomain instead of sending shoppers to a dead address.
        _dns.Records[host] = (token, false);
        await Send(owner, HttpMethod.Post, $"/api/store/domains/{id}/check", storeId);
        Assert.DoesNotContain(host, await StoreUrl(owner, storeId));
    }

    [Fact]
    public async Task The_first_store_to_prove_ownership_gets_the_domain()
    {
        var (first, firstStore) = await OwnerWithStore();
        var (second, secondStore) = await OwnerWithStore();
        var host = UniqueHost();

        var a = await (await Send(first, HttpMethod.Post, "/api/store/domains", firstStore, new { hostname = host })).Content.ReadFromJsonAsync<JsonElement>();
        var b = await (await Send(second, HttpMethod.Post, "/api/store/domains", secondStore, new { hostname = host })).Content.ReadFromJsonAsync<JsonElement>();

        _dns.Records[host] = (Token(b), true); // the second store's TXT record is the one in DNS
        Assert.Equal(HttpStatusCode.OK, (await Send(second, HttpMethod.Post, $"/api/store/domains/{b.GetProperty("id")}/check", secondStore)).StatusCode);

        _dns.Records[host] = (Token(a), true);
        var late = await Send(first, HttpMethod.Post, $"/api/store/domains/{a.GetProperty("id")}/check", firstStore);
        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        Assert.Contains("another Flowshop store", await late.Content.ReadAsStringAsync());

        var third = await OwnerWithStore();
        var refused = await Send(third.Client, HttpMethod.Post, "/api/store/domains", third.StoreId, new { hostname = host });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task Removing_the_primary_domain_moves_the_store_back_to_its_subdomain()
    {
        var (owner, storeId) = await OwnerWithStore();
        var host = UniqueHost();
        var domain = await (await Send(owner, HttpMethod.Post, "/api/store/domains", storeId, new { hostname = host })).Content.ReadFromJsonAsync<JsonElement>();
        _dns.Records[host] = (Token(domain), true);
        await Send(owner, HttpMethod.Post, $"/api/store/domains/{domain.GetProperty("id")}/check", storeId);
        Assert.Contains(host, await StoreUrl(owner, storeId));

        Assert.Equal(HttpStatusCode.NoContent, (await Send(owner, HttpMethod.Delete, $"/api/store/domains/{domain.GetProperty("id")}", storeId)).StatusCode);
        Assert.DoesNotContain(host, await StoreUrl(owner, storeId));
        Assert.Empty((await (await Send(owner, HttpMethod.Get, "/api/store/domains", storeId)).Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
    }

    [Theory]
    [InlineData("192.168.0.1")]
    [InlineData("shop.example.co.za:8080")]
    [InlineData("not a domain")]
    [InlineData("localhost")]
    [InlineData("mystore.myflowshop.co.za")] // already a Flowshop address (the root domain in appsettings.json)
    public async Task Nonsense_domains_are_refused(string hostname)
    {
        var (owner, storeId) = await OwnerWithStore();
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(owner, HttpMethod.Post, "/api/store/domains", storeId, new { hostname })).StatusCode);
    }

    [Fact]
    public async Task Strangers_cannot_see_or_change_a_stores_domains()
    {
        var (owner, storeId) = await OwnerWithStore();
        var domain = await (await Send(owner, HttpMethod.Post, "/api/store/domains", storeId, new { hostname = UniqueHost() })).Content.ReadFromJsonAsync<JsonElement>();
        var (stranger, strangerStore) = await OwnerWithStore();

        Assert.Equal(HttpStatusCode.Forbidden, (await Send(stranger, HttpMethod.Get, "/api/store/domains", storeId)).StatusCode);
        // With their own store header, the other store's domain simply doesn't exist.
        Assert.Equal(HttpStatusCode.NotFound, (await Send(stranger, HttpMethod.Delete, $"/api/store/domains/{domain.GetProperty("id")}", strangerStore)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(stranger, HttpMethod.Post, $"/api/store/domains/{domain.GetProperty("id")}/check", strangerStore)).StatusCode);
    }

    // ---- helpers ----

    private static string Token(JsonElement domain) =>
        domain.GetProperty("records").EnumerateArray().First(r => r.GetProperty("type").GetString() == "TXT")
            .GetProperty("value").GetString()!.Replace("flowshop-verify=", "");

    private static async Task<string> StoreUrl(HttpClient client, Guid storeId)
    {
        var stores = await client.GetFromJsonAsync<JsonElement>("/api/stores/mine");
        return stores.EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == storeId).GetProperty("storeUrl").GetString()!;
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, Guid storeId, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add(StoreHeader, storeId.ToString());
        if (body is not null) request.Content = JsonContent.Create(body);
        return client.SendAsync(request);
    }

    private async Task<(HttpClient Client, Guid StoreId)> OwnerWithStore()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var email = $"owner-{Guid.NewGuid():N}@example.com";
        Assert.True((await client.PostAsJsonAsync("/api/auth/register", new { email, password = Password })).IsSuccessStatusCode);
        Assert.True((await client.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email, password = Password })).IsSuccessStatusCode);
        var response = await client.PostAsJsonAsync("/api/stores", new { name = "Domain Store", subdomain = $"s{Guid.NewGuid():N}"[..20] });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (client, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    private static string UniqueHost() => $"www.shop{Guid.NewGuid():N}"[..20] + ".co.za";
}
