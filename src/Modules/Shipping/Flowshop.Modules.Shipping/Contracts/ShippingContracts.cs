using Flowshop.Modules.Shipping.Domain;

namespace Flowshop.Modules.Shipping.Contracts;

/// <summary>For <see cref="DeliveryProvider.BobGo"/>, <see cref="PriceCents"/> is the fallback used when live prices can't be fetched.</summary>
public sealed record DeliveryMethodDto(
    Guid Id, DeliveryKind Kind, string Name, long PriceCents, long? FreeOverCents,
    string? Estimate, string? CollectionAddress, bool Enabled, DeliveryProvider Provider = DeliveryProvider.None);

public sealed record SaveDeliveryMethodRequest(
    DeliveryKind Kind, string Name, long PriceCents, long? FreeOverCents = null,
    string? Estimate = null, string? CollectionAddress = null, bool Enabled = true,
    DeliveryProvider Provider = DeliveryProvider.None);

/// <summary>Where parcels are collected from (the merchant's address), for courier quotes.</summary>
public sealed record ShipFromDto(string? Company, string Street, string? Suburb, string City, string Province, string PostalCode);

/// <summary>A store's courier connections. The Bob Go API key is never sent back, only a hint of it.</summary>
public sealed record ShippingSettingsDto(
    bool BobGoConnected, string? BobGoKeyHint, bool BobGoSandbox, ShipFromDto? ShipFrom,
    int DefaultWeightGrams, string? PargoMapToken);

/// <summary>An empty <see cref="BobGoApiKey"/> keeps the saved key; <see cref="DisconnectBobGo"/> removes it.</summary>
public sealed record SaveShippingSettingsRequest(
    string? BobGoApiKey = null, bool DisconnectBobGo = false, bool BobGoSandbox = false, ShipFromDto? ShipFrom = null,
    int DefaultWeightGrams = ShippingRules.DefaultWeightGrams, string? PargoMapToken = null);

/// <summary>The shopper's address, as typed at checkout.</summary>
public sealed record QuoteAddress(string Street, string? Suburb, string City, string Province, string PostalCode);

/// <summary>One cart line. A null weight uses the store's default weight.</summary>
public sealed record QuoteItem(string Description, long UnitPriceCents, int Quantity, int? WeightGrams);

/// <summary>A price the shopper can choose. <see cref="Id"/> identifies the courier service across quotes.</summary>
public sealed record CourierRateDto(string Id, string Name, long PriceCents, string? Estimate);

/// <summary>
/// Live prices for an address. <see cref="Fallback"/>: the courier couldn't be reached (or isn't set up), so the
/// method's own flat price is offered instead.
/// </summary>
public sealed record QuoteResult(IReadOnlyList<CourierRateDto> Rates, bool Fallback, string? Problem);

public static class ShippingRules
{
    public const int DefaultWeightGrams = 1000;
    public const int MaxWeightGrams = 1_000_000;
}
