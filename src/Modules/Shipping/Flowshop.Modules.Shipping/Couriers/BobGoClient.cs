using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Shipping.Couriers;

public sealed class ShippingOptions
{
    public const string Section = "Shipping";
    public string BobGoProductionUrl { get; set; } = "https://api.bobgo.co.za";
    public string BobGoSandboxUrl { get; set; } = "https://api.sandbox.bobgo.co.za";
    /// <summary>Pargo's pickup point map, shown to shoppers in a dialog (the store's token is added).</summary>
    public string PargoMapUrl { get; set; } = "https://map.pargo.co.za/";
}

public sealed record BobGoAddress(string? Company, string Street, string? Suburb, string City, string Province, string PostalCode, string Type = "unknown");

public sealed record BobGoItem(string Description, decimal PriceRands, int Quantity, decimal WeightKg);

/// <summary>A rate as Bob Go returned it (prices in rands).</summary>
public sealed record BobGoRate(long Id, string ServiceName, decimal TotalPrice, string? Description, string? MinDeliveryDate, string? MaxDeliveryDate, int Priority);

/// <summary>Bob Go said no: a bad key (<see cref="Unauthorized"/>) or anything else that isn't a list of rates.</summary>
public sealed class BobGoException(string message, bool unauthorized = false) : Exception(message)
{
    public bool Unauthorized { get; } = unauthorized;
}

public interface IBobGoClient
{
    /// <summary>The checkout rates the merchant set up in Bob Go (their service levels, markups and rules) for this cart.</summary>
    Task<IReadOnlyList<BobGoRate>> CheckoutRatesAsync(string apiKey, bool sandbox, BobGoAddress from, BobGoAddress to,
        IReadOnlyList<BobGoItem> items, decimal declaredValue, CancellationToken ct);
}

/// <summary>
/// Calls Bob Go's public API (POST /v2/rates-at-checkout, bearer API key). Written from Bob Go's developer
/// documentation; only the fields we need are read and unknown ones are ignored.
/// </summary>
public sealed class BobGoClient(HttpClient http, IOptions<ShippingOptions> options) : IBobGoClient
{
    public const string HttpClientName = "bobgo";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Bob Go stores provinces as these codes.</summary>
    public static string ZoneCode(string province) => province.Trim().ToLowerInvariant() switch
    {
        "eastern cape" => "EC",
        "free state" => "FS",
        "gauteng" => "GP",
        "kwazulu-natal" or "kwazulu natal" => "KZN",
        "limpopo" => "LP",
        "mpumalanga" => "MP",
        "northern cape" => "NC",
        "north west" => "NW",
        "western cape" => "WC",
        var other => other.ToUpperInvariant(),
    };

    public async Task<IReadOnlyList<BobGoRate>> CheckoutRatesAsync(string apiKey, bool sandbox, BobGoAddress from, BobGoAddress to,
        IReadOnlyList<BobGoItem> items, decimal declaredValue, CancellationToken ct)
    {
        var o = options.Value;
        var url = (sandbox ? o.BobGoSandboxUrl : o.BobGoProductionUrl).TrimEnd('/') + "/v2/rates-at-checkout";
        var body = new
        {
            collection_address = Address(from),
            delivery_address = Address(to),
            items = items.Select(i => new
            {
                description = i.Description,
                price = i.PriceRands,
                quantity = i.Quantity,
                weight_kg = i.WeightKg,
            }).ToList(),
            declared_value = declaredValue,
            order_total_price = declaredValue,
        };

        // Buffered (with a Content-Length), not streamed chunked: not every API reads chunked request bodies.
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, Json), System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new BobGoException("Bob Go didn't accept the API key.", unauthorized: true);
        if (!response.IsSuccessStatusCode)
            throw new BobGoException($"Bob Go answered {(int)response.StatusCode}.");

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return ParseRates(doc.RootElement);
    }

    /// <summary>Reads the "rates" array; null or empty means nothing delivers there.</summary>
    public static IReadOnlyList<BobGoRate> ParseRates(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("rates", out var rates) || rates.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<BobGoRate>();
        foreach (var r in rates.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) continue;
            var name = Str(r, "service_name");
            var price = Num(r, "total_price");
            if (string.IsNullOrWhiteSpace(name) || price is not { } total || total < 0) continue;
            list.Add(new BobGoRate(
                Num(r, "id") is { } id ? (long)id : 0, name.Trim(), total, Str(r, "description"),
                Str(r, "min_delivery_date"), Str(r, "max_delivery_date"),
                Num(r, "service_level_priority") is { } p ? (int)p : int.MaxValue));
        }
        return list.OrderBy(r => r.Priority).ThenBy(r => r.TotalPrice).ToList();
    }

    private static object Address(BobGoAddress a) => new
    {
        type = a.Type,
        company = string.IsNullOrWhiteSpace(a.Company) ? null : a.Company,
        street_address = a.Street,
        local_area = a.Suburb ?? "",
        city = a.City,
        zone = ZoneCode(a.Province),
        code = a.PostalCode,
        country = "ZA",
    };

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static decimal? Num(JsonElement e, string name) =>
        !e.TryGetProperty(name, out var v) ? null
        : v.ValueKind == JsonValueKind.Number ? v.GetDecimal()
        : v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d
        : null;
}
