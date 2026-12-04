using Flowshop.BuildingBlocks.Persistence;

namespace Flowshop.Modules.Shipping.Domain;

public enum DeliveryKind
{
    /// <summary>Door-to-door courier (The Courier Guy, Bob Go, Aramex ...).</summary>
    Courier = 1,
    /// <summary>Lockers and pickup points (Pargo, PUDO, Paxi).</summary>
    PickupPoint = 2,
    /// <summary>The shopper collects from the merchant.</summary>
    Collection = 3,
}

/// <summary>Who prices or fulfils a delivery option.</summary>
public enum DeliveryProvider
{
    /// <summary>The merchant's own flat price.</summary>
    None = 0,
    /// <summary>Live courier prices for the shopper's address from the merchant's Bob Go account.</summary>
    BobGo = 1,
    /// <summary>The shopper picks a Pargo point on Pargo's map; the merchant's flat price.</summary>
    Pargo = 2,
}

/// <summary>A delivery option shoppers can pick at checkout: a flat price, or live courier quotes (Bob Go).</summary>
public sealed class DeliveryMethod : ITenantOwned
{
    private DeliveryMethod() { } // EF

    public DeliveryMethod(DateTimeOffset now)
    {
        Id = Guid.CreateVersion7();
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public DeliveryKind Kind { get; private set; }
    public string Name { get; private set; } = default!;
    public long PriceCents { get; private set; }
    /// <summary>Free when the order total (VAT incl.) reaches this amount.</summary>
    public long? FreeOverCents { get; private set; }
    public string? Estimate { get; private set; }
    public string? CollectionAddress { get; private set; }
    public bool Enabled { get; private set; } = true;
    public DeliveryProvider Provider { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public void Update(DeliveryKind kind, string name, long priceCents, long? freeOverCents, string? estimate, string? collectionAddress,
        bool enabled, DeliveryProvider provider = DeliveryProvider.None)
    {
        Provider = provider;
        Kind = kind;
        Name = name;
        PriceCents = priceCents;
        FreeOverCents = freeOverCents;
        Estimate = estimate;
        CollectionAddress = kind == DeliveryKind.Collection ? collectionAddress : null;
        Enabled = enabled;
    }
}
