using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Orders.Domain;

namespace Flowshop.Modules.Orders.Contracts;

public sealed record CartLineDto(Guid VariantId, int Quantity);

public sealed record AddressDto(string Line1, string? Line2, string? Suburb, string City, string Province, string PostalCode);

public sealed record OrderLineDto(Guid VariantId, Guid ProductId, string Title, string? VariantTitle, string? Sku, string? ImageUrl,
    long UnitPriceCents, int Quantity, long TotalCents);

public sealed record SellerDto(string Name, string? LegalName, string? VatNumber, string? Address, string? Email, string? Phone);

public sealed record OrderDto(
    Guid Id,
    int Number,
    OrderStatus Status,
    string AccessToken,
    string Email,
    string Phone,
    string FirstName,
    string LastName,
    string? Note,
    DeliveryType DeliveryType,
    string DeliveryName,
    string? DeliveryEstimate,
    AddressDto? ShippingAddress,
    string? PickupDetails,
    IReadOnlyList<OrderLineDto> Lines,
    long SubtotalCents,
    long ShippingCents,
    long TotalCents,
    long VatCents,
    SellerDto Seller,
    string PaymentProvider,
    bool PaymentTestMode,
    string? PaymentReference,
    DateTimeOffset? PaymentDueAt,
    string? Attention,
    string? TrackingNumber,
    string? TrackingUrl,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PaidAt,
    DateTimeOffset? FulfilledAt,
    DateTimeOffset? CancelledAt,
    string? CancelReason)
{
    public string CustomerName => $"{FirstName} {LastName}";
    public int ItemCount => Lines.Sum(l => l.Quantity);
}

public sealed record OrderSummaryDto(
    Guid Id, int Number, OrderStatus Status, string CustomerName, string Email, long TotalCents, int ItemCount,
    string PaymentProvider, string? Attention, DateTimeOffset CreatedAt);

/// <summary>Everything checkout has already worked out (prices from the catalogue, delivery, seller). Orders just stores it.</summary>
public sealed record NewOrder(
    string Email,
    string Phone,
    string FirstName,
    string LastName,
    string? Note,
    DeliveryType DeliveryType,
    string DeliveryName,
    string? DeliveryEstimate,
    AddressDto? ShippingAddress,
    string? PickupDetails,
    IReadOnlyList<OrderLineDto> Lines,
    long ShippingCents,
    SellerDto Seller,
    string PaymentProvider,
    bool PaymentTestMode,
    TimeSpan PaymentWindow);

public sealed record FulfilOrderRequest(string? TrackingNumber, string? TrackingUrl);
public sealed record CancelOrderRequest(string? Reason);

public enum PaymentRecordResult { Accepted, Duplicate, OrderNotFound, AmountMismatch }

// ---- Messages (outbox). Handlers live in the Platform host, which owns the background work.

/// <summary>A shopper placed an order (payment may still be outstanding).</summary>
[MessageType("orders.order-placed.v1")]
public sealed record OrderPlaced(Guid StoreId, Guid OrderId) : IMessage;

[MessageType("orders.order-paid.v1")]
public sealed record OrderPaid(Guid StoreId, Guid OrderId) : IMessage;

[MessageType("orders.order-fulfilled.v1")]
public sealed record OrderFulfilled(Guid StoreId, Guid OrderId) : IMessage;

/// <summary>Delayed: arrives when the payment window ends. Cancels the order and frees its stock if still unpaid.</summary>
[MessageType("orders.payment-window-ended.v1")]
public sealed record PaymentWindowEnded(Guid StoreId, Guid OrderId) : IMessage;
