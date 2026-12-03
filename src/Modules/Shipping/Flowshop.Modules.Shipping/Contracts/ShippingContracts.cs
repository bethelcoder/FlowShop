using Flowshop.Modules.Shipping.Domain;

namespace Flowshop.Modules.Shipping.Contracts;

public sealed record DeliveryMethodDto(
    Guid Id, DeliveryKind Kind, string Name, long PriceCents, long? FreeOverCents,
    string? Estimate, string? CollectionAddress, bool Enabled);

public sealed record SaveDeliveryMethodRequest(
    DeliveryKind Kind, string Name, long PriceCents, long? FreeOverCents = null,
    string? Estimate = null, string? CollectionAddress = null, bool Enabled = true);
