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

/// <summary>A delivery option shoppers can pick at checkout. Flat rate for now; live courier quotes come in Phase 5.</summary>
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
    public DateTimeOffset CreatedAt { get; private set; }

    public void Update(DeliveryKind kind, string name, long priceCents, long? freeOverCents, string? estimate, string? collectionAddress, bool enabled)
    {
        Kind = kind;
        Name = name;
        PriceCents = priceCents;
        FreeOverCents = freeOverCents;
        Estimate = estimate;
        CollectionAddress = kind == DeliveryKind.Collection ? collectionAddress : null;
        Enabled = enabled;
    }
}
