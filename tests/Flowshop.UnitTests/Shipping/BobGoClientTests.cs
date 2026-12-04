using System.Net;
using System.Text;
using System.Text.Json;
using Flowshop.Modules.Shipping.Couriers;
using Microsoft.Extensions.Options;

namespace Flowshop.UnitTests.Shipping;

public class BobGoClientTests
{
    private sealed class Recorder(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string? RequestBody;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static readonly BobGoAddress From = new("Mama's Kitchen", "12 Long St", "Cape Town City Centre", "Cape Town", "Western Cape", "8001", "business");
    private static readonly BobGoAddress To = new(null, "5 Vilakazi St", "Orlando West", "Soweto", "Gauteng", "1804", "residential");

    private static (BobGoClient Client, Recorder Handler) Client(HttpStatusCode status, string body)
    {
        var handler = new Recorder(status, body);
        return (new BobGoClient(new HttpClient(handler), Options.Create(new ShippingOptions())), handler);
    }

    private const string TwoRates = """
        {"rates":[
          {"id":2002,"service_name":"Express","total_price":159.5,"base_rate":140,"min_delivery_date":"2026-12-07","max_delivery_date":"2026-12-07","service_level_priority":2,"type":"door"},
          {"id":1731,"service_name":"Economy","total_price":89.00,"base_rate":79,"description":"2-4 business days","service_level_priority":1,"type":"door"}
        ],"count":2}
        """;

    [Fact]
    public async Task Sends_the_cart_to_the_sandbox_with_the_key_and_reads_the_rates_in_priority_order()
    {
        var (client, handler) = Client(HttpStatusCode.OK, TwoRates);

        var rates = await client.CheckoutRatesAsync("sk_test_123", sandbox: true, From, To,
            [new BobGoItem("Shweshwe dress", 899.00m, 2, 0.45m)], 1798.00m, CancellationToken.None);

        Assert.Equal("https://api.sandbox.bobgo.co.za/v2/rates-at-checkout", handler.Request!.RequestUri!.ToString());
        Assert.Equal("Bearer", handler.Request.Headers.Authorization!.Scheme);
        Assert.Equal("sk_test_123", handler.Request.Headers.Authorization.Parameter);
        Assert.NotNull(handler.Request.Content!.Headers.ContentLength); // sent whole, not chunked

        using var sent = JsonDocument.Parse(handler.RequestBody!);
        var delivery = sent.RootElement.GetProperty("delivery_address");
        Assert.Equal("GP", delivery.GetProperty("zone").GetString());
        Assert.Equal("Orlando West", delivery.GetProperty("local_area").GetString());
        Assert.Equal("5 Vilakazi St", delivery.GetProperty("street_address").GetString());
        Assert.Equal("1804", delivery.GetProperty("code").GetString());
        Assert.Equal("ZA", delivery.GetProperty("country").GetString());
        Assert.Equal("WC", sent.RootElement.GetProperty("collection_address").GetProperty("zone").GetString());
        var item = sent.RootElement.GetProperty("items")[0];
        Assert.Equal(899.00m, item.GetProperty("price").GetDecimal());
        Assert.Equal(0.45m, item.GetProperty("weight_kg").GetDecimal());
        Assert.Equal(2, item.GetProperty("quantity").GetInt32());
        Assert.Equal(1798.00m, sent.RootElement.GetProperty("declared_value").GetDecimal());

        Assert.Equal(["Economy", "Express"], rates.Select(r => r.ServiceName));
        Assert.Equal(1731, rates[0].Id);
        Assert.Equal(89.00m, rates[0].TotalPrice);
    }

    [Fact]
    public async Task Uses_production_when_not_in_sandbox()
    {
        var (client, handler) = Client(HttpStatusCode.OK, """{"rates":[],"count":0}""");
        Assert.Empty(await client.CheckoutRatesAsync("key", false, From, To, [new BobGoItem("x", 1, 1, 1)], 1, CancellationToken.None));
        Assert.StartsWith("https://api.bobgo.co.za/", handler.Request!.RequestUri!.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task Errors_say_whether_the_key_was_refused(HttpStatusCode status, bool unauthorized)
    {
        var (client, _) = Client(status, """{"message":"nope"}""");
        var ex = await Assert.ThrowsAsync<BobGoException>(() =>
            client.CheckoutRatesAsync("key", false, From, To, [new BobGoItem("x", 1, 1, 1)], 1, CancellationToken.None));
        Assert.Equal(unauthorized, ex.Unauthorized);
    }

    [Theory]
    [InlineData("""{"rates":null,"count":0}""")]
    [InlineData("""{"count":0}""")]
    [InlineData("""[]""")]
    [InlineData("""{"rates":[{"id":1,"service_name":"","total_price":10},{"id":2,"service_name":"Broken"},{"id":3,"service_name":"Negative","total_price":-5}]}""")]
    public void Missing_or_unusable_rates_mean_no_delivery(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Empty(BobGoClient.ParseRates(doc.RootElement));
    }

    [Fact]
    public void Prices_sent_as_strings_are_read_too()
    {
        using var doc = JsonDocument.Parse("""{"rates":[{"id":"7","service_name":"Locker","total_price":"65.50"}]}""");
        var rate = Assert.Single(BobGoClient.ParseRates(doc.RootElement));
        Assert.Equal(65.50m, rate.TotalPrice);
        Assert.Equal(7, rate.Id);
    }

    [Theory]
    [InlineData("KwaZulu-Natal", "KZN")]
    [InlineData("north west", "NW")]
    [InlineData("Free State", "FS")]
    public void Provinces_become_bob_go_zone_codes(string province, string code) => Assert.Equal(code, BobGoClient.ZoneCode(province));
}
