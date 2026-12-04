using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Catalog.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Flowshop.IntegrationTests;

public class ProductImportTests(FlowshopApiFactory factory) : IClassFixture<FlowshopApiFactory>
{
    private const string Password = "correct-horse-battery";
    private const string StoreHeader = "X-Flowshop-Store";

    private const string ShopifyFile = """
        Handle,Title,Body (HTML),Type,Option1 Name,Option1 Value,Variant SKU,Variant Price,Image Src,Status
        wrap-dress,Wrap Dress,<p>Cotton</p>,Dresses,Size,S,WD-S,899.00,https://cdn.example.com/front.jpg,active
        wrap-dress,,,,,M,WD-M,899.00,https://cdn.example.com/back.jpg,
        lip-balm,Lip Balm,,Beauty,Title,Default Title,LB,45,,draft
        broken,Too Long Title,,,Title,Default Title,,99999999,,active
        """;

    [Fact]
    public async Task Preview_saves_nothing_then_import_creates_products_collections_and_queues_photos()
    {
        var (owner, storeId) = await OwnerWithStore();

        var preview = await Import(owner, storeId, ShopifyFile, save: false);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var report = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Shopify", report.GetProperty("format").GetString());
        Assert.False(report.GetProperty("imported").GetBoolean());
        Assert.Equal(2, report.GetProperty("created").GetInt32());
        Assert.Equal(1, report.GetProperty("invalid").GetInt32()); // R999,999.99 is over the limit
        Assert.Equal(2, report.GetProperty("photosQueued").GetInt32());
        Assert.Equal(["Dresses", "Beauty"], report.GetProperty("newCollections").EnumerateArray().Select(e => e.GetString()));
        Assert.Empty(await Products(owner, storeId));

        var imported = await (await Import(owner, storeId, ShopifyFile, save: true)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(imported.GetProperty("imported").GetBoolean());
        Assert.Equal(2, imported.GetProperty("created").GetInt32());

        var products = await Products(owner, storeId);
        Assert.Equal(2, products.Count);
        var dress = await owner.SendAsync(Get($"/api/catalog/products/{products.Single(p => p.GetProperty("handle").GetString() == "wrap-dress").GetProperty("id")}", storeId));
        var detail = await dress.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, detail.GetProperty("variants").GetArrayLength());
        Assert.Equal("Cotton", detail.GetProperty("description").GetString());
        Assert.Single(detail.GetProperty("collectionIds").EnumerateArray());
        Assert.Empty(detail.GetProperty("images").EnumerateArray()); // copied later, in the background

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var messages = await db.Set<OutboxMessage>().Where(m => m.Type == "catalog.copy-product-images.v1").ToListAsync();
        Assert.Contains(messages, m => m.Payload.Contains(storeId.ToString()) && m.Payload.Contains("https://cdn.example.com/back.jpg"));
    }

    [Fact]
    public async Task Importing_the_same_file_again_only_adds_whats_missing()
    {
        var (owner, storeId) = await OwnerWithStore();
        await Import(owner, storeId, ShopifyFile, save: true);

        var again = await (await Import(owner, storeId, ShopifyFile, save: true)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, again.GetProperty("created").GetInt32());
        Assert.Equal(2, again.GetProperty("alreadyExist").GetInt32());
        Assert.Empty(again.GetProperty("newCollections").EnumerateArray());
        Assert.Equal(2, (await Products(owner, storeId)).Count);
    }

    [Fact]
    public async Task Woo_products_with_the_same_name_get_different_addresses()
    {
        var (owner, storeId) = await OwnerWithStore();
        const string woo = """
            ID,Type,SKU,Name,Published,Regular price,Categories
            1,simple,A,Key Ring,1,85,Accessories
            2,simple,B,Key Ring,1,90,Accessories
            """;
        var report = await (await Import(owner, storeId, woo, save: true)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("WooCommerce", report.GetProperty("format").GetString());
        Assert.Equal(["key-ring", "key-ring-2"], (await Products(owner, storeId)).Select(p => p.GetProperty("handle").GetString()).Order());
    }

    [Fact]
    public async Task Unknown_files_are_explained()
    {
        var (owner, storeId) = await OwnerWithStore();
        var response = await Import(owner, storeId, "Name,Price\nShoe,100", save: false);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("didn't recognise", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Staff_cannot_import_and_strangers_cannot_import_into_someone_elses_store()
    {
        var (owner, storeId) = await OwnerWithStore();
        var stranger = await SignedInClient($"stranger-{Guid.NewGuid():N}@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await Import(stranger, storeId, ShopifyFile, save: true)).StatusCode);

        var invite = await owner.SendAsync(Send(HttpMethod.Post, "/api/team/invitations", storeId,
            JsonContent.Create(new { email = $"staff-{Guid.NewGuid():N}@example.com", role = "Staff" })));
        var invitation = await invite.Content.ReadFromJsonAsync<JsonElement>();
        var url = new Uri(invitation.GetProperty("inviteUrl").GetString()!);
        var email = invitation.GetProperty("email").GetString()!;
        var staff = await SignedInClient(email);
        var accepted = await staff.PostAsJsonAsync("/api/invitations/accept", new { token = Uri.UnescapeDataString(url.Query.Split("token=")[1]) });
        Assert.True(accepted.IsSuccessStatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await Import(staff, storeId, ShopifyFile, save: true)).StatusCode);
        Assert.Empty(await Products(owner, storeId));
    }

    // ---- helpers ----

    private static Task<HttpResponseMessage> Import(HttpClient client, Guid storeId, string csv, bool save)
    {
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        var form = new MultipartFormDataContent { { file, "file", "products.csv" } };
        return client.SendAsync(Send(HttpMethod.Post, $"/api/catalog/import?save={save.ToString().ToLowerInvariant()}", storeId, form));
    }

    private static async Task<List<JsonElement>> Products(HttpClient client, Guid storeId) =>
        (await (await client.SendAsync(Get("/api/catalog/products", storeId))).Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();

    private static HttpRequestMessage Get(string url, Guid storeId) => Send(HttpMethod.Get, url, storeId, null);

    private static HttpRequestMessage Send(HttpMethod method, string url, Guid storeId, HttpContent? content)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Add(StoreHeader, storeId.ToString());
        return request;
    }

    private async Task<(HttpClient Client, Guid StoreId)> OwnerWithStore()
    {
        var client = await SignedInClient($"owner-{Guid.NewGuid():N}@example.com");
        var response = await client.PostAsJsonAsync("/api/stores", new { name = "Import Store", subdomain = $"s{Guid.NewGuid():N}"[..20] });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (client, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    private async Task<HttpClient> SignedInClient(string email)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        Assert.True((await client.PostAsJsonAsync("/api/auth/register", new { email, password = Password })).IsSuccessStatusCode);
        Assert.True((await client.PostAsJsonAsync("/api/auth/login?useCookies=true", new { email, password = Password })).IsSuccessStatusCode);
        return client;
    }
}
