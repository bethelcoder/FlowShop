using Flowshop.BuildingBlocks.Persistence;

namespace Flowshop.Modules.Orders.Domain;

/// <summary>A shopper's basket. The browser holds a random token; we store only its SHA-256 hash.</summary>
public sealed class Cart : ITenantOwned
{
    private Cart() { } // EF

    public Cart(string tokenHash, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7();
        TokenHash = tokenHash;
        CreatedAt = UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string TokenHash { get; private set; } = default!;
    public List<CartLine> Lines { get; private set; } = [];
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void Touch(DateTimeOffset now) => UpdatedAt = now;
}

public sealed class CartLine
{
    public Guid VariantId { get; set; }
    public int Quantity { get; set; }
}

public enum OrderStatus
{
    /// <summary>Placed; waiting for the gateway (or the shopper's EFT). Stock is reserved.</summary>
    AwaitingPayment = 0,
    Paid = 1,
    Fulfilled = 2,
    Cancelled = 3,
}

public enum DeliveryType
{
    Courier = 0,
    PickupPoint = 1,
    Collection = 2,
}

public sealed class OrderLine
{
    public Guid VariantId { get; set; }
    public Guid ProductId { get; set; }
    public string Title { get; set; } = default!;
    public string? VariantTitle { get; set; }
    public string? Sku { get; set; }
    public string? ImageUrl { get; set; }
    public long UnitPriceCents { get; set; }
    public int Quantity { get; set; }
    public long TotalCents => UnitPriceCents * Quantity;
}

public sealed class Address
{
    public string Line1 { get; set; } = default!;
    public string? Line2 { get; set; }
    public string? Suburb { get; set; }
    public string City { get; set; } = default!;
    public string Province { get; set; } = default!;
    public string PostalCode { get; set; } = default!;
}

/// <summary>The seller as it was when the order was placed. Invoices must not change when the store's details do.</summary>
public sealed class Seller
{
    public string Name { get; set; } = default!;
    public string? LegalName { get; set; }
    public string? VatNumber { get; set; }
    public string? Address { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
}

/// <summary>
/// An order is a snapshot: product names, prices and the seller's details are copied in, so later catalogue
/// or store changes never alter what the shopper bought or the invoice they received.
/// </summary>
public sealed class Order : ITenantOwned
{
    private Order() { } // EF

    public Order(int number, string accessToken, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7();
        Number = number;
        AccessToken = accessToken;
        CreatedAt = UpdatedAt = now;
        Status = OrderStatus.AwaitingPayment;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    /// <summary>Per-store order and invoice number (#1001, #1002 ...).</summary>
    public int Number { get; private set; }
    /// <summary>Secret for the shopper's order-status link (a capability URL, like a tracking link).</summary>
    public string AccessToken { get; private set; } = default!;
    public OrderStatus Status { get; private set; }

    public string Email { get; set; } = default!;
    public string Phone { get; set; } = default!;
    public string FirstName { get; set; } = default!;
    public string LastName { get; set; } = default!;
    public string? Note { get; set; }

    public DeliveryType DeliveryType { get; set; }
    public string DeliveryName { get; set; } = default!;
    public string? DeliveryEstimate { get; set; }
    /// <summary>Where the parcel goes (courier), or the shopper's chosen pickup point / the store's collection address.</summary>
    public Address? ShippingAddress { get; set; }
    public string? PickupDetails { get; set; }

    public List<OrderLine> Lines { get; set; } = [];
    public long SubtotalCents { get; set; }
    public long ShippingCents { get; set; }
    public long TotalCents { get; set; }
    /// <summary>VAT included in <see cref="TotalCents"/> (15%), or 0 if the seller isn't VAT registered.</summary>
    public long VatCents { get; set; }
    public Seller Seller { get; set; } = new();

    public string PaymentProvider { get; set; } = default!;
    public bool PaymentTestMode { get; set; }
    /// <summary>The gateway's id for this payment (checkout id, pf_payment_id, Ozow TransactionId).</summary>
    public string? PaymentReference { get; private set; }
    /// <summary>Stock for unpaid orders is held until then; afterwards the order is cancelled.</summary>
    public DateTimeOffset? PaymentDueAt { get; set; }
    /// <summary>Something a person should look at (e.g. a payment arrived after the order had expired).</summary>
    public string? Attention { get; private set; }
    public bool StockReleased { get; private set; }

    public string? TrackingNumber { get; private set; }
    public string? TrackingUrl { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? PaidAt { get; private set; }
    public DateTimeOffset? FulfilledAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public string? CancelReason { get; private set; }

    public void SetPaymentReference(string reference, DateTimeOffset now)
    {
        PaymentReference = reference;
        UpdatedAt = now;
    }

    /// <returns>False if it was already paid (a repeated webhook): nothing changes.</returns>
    public bool MarkPaid(string? reference, DateTimeOffset now)
    {
        if (Status is OrderStatus.Paid or OrderStatus.Fulfilled) return false;
        if (Status == OrderStatus.Cancelled)
            Attention = "Payment arrived after this order was cancelled. Check stock before sending it, or refund the shopper.";
        Status = OrderStatus.Paid;
        PaymentReference = reference ?? PaymentReference;
        PaidAt = now;
        CancelledAt = null;
        CancelReason = null;
        UpdatedAt = now;
        return true;
    }

    public bool Fulfil(string? trackingNumber, string? trackingUrl, DateTimeOffset now)
    {
        if (Status != OrderStatus.Paid) return false;
        Status = OrderStatus.Fulfilled;
        TrackingNumber = trackingNumber;
        TrackingUrl = trackingUrl;
        FulfilledAt = now;
        UpdatedAt = now;
        return true;
    }

    /// <returns>True when the order was cancelled now and its stock must go back on the shelf.</returns>
    public bool Cancel(string reason, DateTimeOffset now)
    {
        if (Status is OrderStatus.Cancelled or OrderStatus.Fulfilled) return false;
        Status = OrderStatus.Cancelled;
        CancelReason = reason;
        CancelledAt = now;
        UpdatedAt = now;
        return true;
    }

    public void MarkStockReleased() => StockReleased = true;
    public void ClearAttention(DateTimeOffset now) { Attention = null; UpdatedAt = now; }
    public void Flag(string attention, DateTimeOffset now) { Attention = attention; UpdatedAt = now; }
}

/// <summary>Per-store order numbers. One row per store, incremented atomically.</summary>
public sealed class OrderCounter : ITenantOwned
{
    public Guid TenantId { get; set; }
    public int LastNumber { get; set; }
}

/// <summary>
/// Every payment notification we accepted, so a gateway retrying the same webhook is recognised and ignored
/// (unique per store + provider + the gateway's event id).
/// </summary>
public sealed class PaymentEvent : ITenantOwned
{
    private PaymentEvent() { } // EF

    public PaymentEvent(Guid orderId, string provider, string externalId, string kind, long amountCents, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7();
        OrderId = orderId;
        Provider = provider;
        ExternalId = externalId;
        Kind = kind;
        AmountCents = amountCents;
        ReceivedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid OrderId { get; private set; }
    public string Provider { get; private set; } = default!;
    public string ExternalId { get; private set; } = default!;
    public string Kind { get; private set; } = default!;
    public long AmountCents { get; private set; }
    public DateTimeOffset ReceivedAt { get; private set; }
}
