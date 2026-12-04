using Flowshop.Modules.Shipping.Contracts;
using Flowshop.Modules.Shipping.Couriers;
using Flowshop.Modules.Shipping.Domain;
using Microsoft.Extensions.Logging;

namespace Flowshop.Modules.Shipping.Application;

/// <summary>
/// Live delivery prices for the shopper's address. If the courier can't be reached, checkout still works:
/// the method's flat price is offered instead (and the merchant sees why in the logs).
/// </summary>
public sealed class CourierQuoteService(ShippingSettingsService settings, IBobGoClient bobGo, ILogger<CourierQuoteService> logger)
{
    public const string FallbackRateId = "standard";
    public const int MaxRates = 8;

    public async Task<QuoteResult> QuoteAsync(DeliveryMethodDto method, QuoteAddress to, IReadOnlyList<QuoteItem> items, CancellationToken ct = default)
    {
        var subtotal = items.Sum(i => i.UnitPriceCents * i.Quantity);
        if (method.Provider != DeliveryProvider.BobGo) return Fallback(method, subtotal, null);

        var (store, key) = await settings.LoadForQuotingAsync(ct);
        if (store is null || key is null || !store.HasShipFrom)
            return Fallback(method, subtotal, "Bob Go isn't connected, or the collection address is missing.");

        var from = new BobGoAddress(store.ShipFromCompany, store.ShipFromStreet!, store.ShipFromSuburb, store.ShipFromCity!, store.ShipFromProvince!, store.ShipFromPostalCode!, "business");
        var destination = new BobGoAddress(null, to.Street, to.Suburb, to.City, to.Province, to.PostalCode, "residential");
        var parcels = items.Select(i => new BobGoItem(i.Description, i.UnitPriceCents / 100m, i.Quantity,
            (i.WeightGrams ?? store.DefaultWeightGrams) / 1000m)).ToList();

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10)); // the shopper is waiting
            var rates = await bobGo.CheckoutRatesAsync(key, store.BobGoSandbox, from, destination, parcels, subtotal / 100m, timeout.Token);
            var options = rates.Take(MaxRates).Select(r => new CourierRateDto(
                r.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), r.ServiceName,
                Free(method, subtotal) ? 0 : (long)Math.Round(r.TotalPrice * 100m, MidpointRounding.AwayFromZero),
                Estimate(r))).DistinctBy(r => r.Id).ToList();
            return new QuoteResult(options, false, options.Count == 0 ? "No courier service delivers to this address." : null);
        }
        catch (Exception ex) when (ex is BobGoException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Bob Go quote failed for delivery method {MethodId}; offering the flat price", method.Id);
            return Fallback(method, subtotal, ex is BobGoException { Unauthorized: true } ? "Bob Go didn't accept the API key." : "Bob Go couldn't be reached.");
        }
    }

    public static bool Free(DeliveryMethodDto method, long subtotal) => method.FreeOverCents is { } over && subtotal >= over;

    private static QuoteResult Fallback(DeliveryMethodDto method, long subtotal, string? problem) =>
        new([new CourierRateDto(FallbackRateId, method.Name, Free(method, subtotal) ? 0 : method.PriceCents, method.Estimate)], true, problem);

    private static string? Estimate(BobGoRate r)
    {
        static string? Day(string? iso) => DateOnly.TryParseExact(iso, "yyyy-MM-dd", out var d) ? d.ToString("ddd d MMM", System.Globalization.CultureInfo.GetCultureInfo("en-ZA")) : null;
        var (min, max) = (Day(r.MinDeliveryDate), Day(r.MaxDeliveryDate));
        if (min is not null && max is not null) return min == max ? $"Arrives {min}" : $"Arrives {min} – {max}";
        return string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim();
    }
}
