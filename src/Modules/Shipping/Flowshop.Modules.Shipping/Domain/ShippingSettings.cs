using Flowshop.BuildingBlocks.Persistence;

namespace Flowshop.Modules.Shipping.Domain;

/// <summary>One row per store: courier accounts and the address parcels are collected from.</summary>
public sealed class ShippingSettings : ITenantOwned
{
    private ShippingSettings() { } // EF

    public ShippingSettings(DateTimeOffset now)
    {
        Id = Guid.CreateVersion7();
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }

    /// <summary>The Bob Go API key, encrypted with Data Protection (bound to the store).</summary>
    public string? BobGoKeyProtected { get; private set; }
    public string? BobGoKeyHint { get; private set; }
    public bool BobGoSandbox { get; private set; }

    public string? ShipFromCompany { get; private set; }
    public string? ShipFromStreet { get; private set; }
    public string? ShipFromSuburb { get; private set; }
    public string? ShipFromCity { get; private set; }
    public string? ShipFromProvince { get; private set; }
    public string? ShipFromPostalCode { get; private set; }

    /// <summary>Used for products without a weight.</summary>
    public int DefaultWeightGrams { get; private set; } = 1000;

    /// <summary>Pargo's map token: shown in the shopper's browser, so not a secret.</summary>
    public string? PargoMapToken { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public bool HasShipFrom => ShipFromStreet is not null && ShipFromCity is not null && ShipFromProvince is not null && ShipFromPostalCode is not null;

    public void UseBobGoKey(string? protectedKey, string? hint)
    {
        BobGoKeyProtected = protectedKey;
        BobGoKeyHint = hint;
    }

    public void Update(bool sandbox, string? company, string? street, string? suburb, string? city, string? province, string? postalCode,
        int defaultWeightGrams, string? pargoMapToken, DateTimeOffset now)
    {
        BobGoSandbox = sandbox;
        ShipFromCompany = company;
        ShipFromStreet = street;
        ShipFromSuburb = suburb;
        ShipFromCity = city;
        ShipFromProvince = province;
        ShipFromPostalCode = postalCode;
        DefaultWeightGrams = defaultWeightGrams;
        PargoMapToken = pargoMapToken;
        UpdatedAt = now;
    }
}
