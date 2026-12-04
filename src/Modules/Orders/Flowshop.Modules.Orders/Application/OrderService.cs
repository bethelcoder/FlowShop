using System.Security.Cryptography;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Orders.Contracts;
using Flowshop.Modules.Orders.Domain;
using Flowshop.Modules.Orders.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Orders.Application;

/// <summary>South African VAT. Shop prices include VAT, so the VAT part of a total is total × 15/115.</summary>
public static class Vat
{
    public const decimal Rate = 0.15m;

    public static long IncludedIn(long totalCents) =>
        (long)Math.Round(totalCents * Rate / (1 + Rate), MidpointRounding.AwayFromZero);
}

/// <summary>Orders of the current store. State changes queue messages (emails, stock) in the same transaction.</summary>
public sealed class OrderService(OrdersDbContext db, ITenantContext tenant, TimeProvider clock)
{
    public const int FirstOrderNumber = 1001;

    public async Task<OrderDto> CreateAsync(NewOrder input, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var order = new Order(await NextNumberAsync(ct), CartService.Base64Url(RandomNumberGenerator.GetBytes(24)), now)
        {
            Email = input.Email,
            Phone = input.Phone,
            FirstName = input.FirstName,
            LastName = input.LastName,
            Note = input.Note,
            DeliveryType = input.DeliveryType,
            DeliveryName = input.DeliveryName,
            DeliveryEstimate = input.DeliveryEstimate,
            ShippingAddress = input.ShippingAddress is { } a
                ? new Address { Line1 = a.Line1, Line2 = a.Line2, Suburb = a.Suburb, City = a.City, Province = a.Province, PostalCode = a.PostalCode }
                : null,
            PickupDetails = input.PickupDetails,
            Lines = input.Lines.Select(l => new OrderLine
            {
                VariantId = l.VariantId, ProductId = l.ProductId, Title = l.Title, VariantTitle = l.VariantTitle,
                Sku = l.Sku, ImageUrl = l.ImageUrl, UnitPriceCents = l.UnitPriceCents, Quantity = l.Quantity,
            }).ToList(),
            ShippingCents = input.ShippingCents,
            Seller = new Seller
            {
                Name = input.Seller.Name, LegalName = input.Seller.LegalName, VatNumber = input.Seller.VatNumber,
                Address = input.Seller.Address, Email = input.Seller.Email, Phone = input.Seller.Phone,
            },
            PaymentProvider = input.PaymentProvider,
            PaymentTestMode = input.PaymentTestMode,
            PaymentDueAt = now + input.PaymentWindow,
        };
        order.SubtotalCents = order.Lines.Sum(l => l.TotalCents);
        order.TotalCents = order.SubtotalCents + order.ShippingCents;
        order.VatCents = string.IsNullOrWhiteSpace(order.Seller.VatNumber) ? 0 : Vat.IncludedIn(order.TotalCents);

        db.Orders.Add(order);
        var storeId = tenant.RequireTenantId();
        db.Enqueue(new OrderPlaced(storeId, order.Id), now);
        db.EnqueueDelayed(new PaymentWindowEnded(storeId, order.Id), now, order.PaymentDueAt!.Value);
        await db.SaveChangesAsync(ct);
        return ToDto(order);
    }

    public async Task<OrderDto?> GetAsync(Guid id, CancellationToken ct = default) =>
        await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct) is { } order ? ToDto(order) : null;

    public async Task<OrderDto?> FindByTokenAsync(string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 64) return null;
        return await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.AccessToken == token, ct) is { } order ? ToDto(order) : null;
    }

    public async Task<IReadOnlyList<OrderSummaryDto>> ListAsync(OrderStatus? status = null, string? query = null, int take = 200, CancellationToken ct = default)
    {
        var orders = db.Orders.AsNoTracking();
        if (status is { } s) orders = orders.Where(o => o.Status == s);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim().TrimStart('#').ToLower();
            orders = int.TryParse(q, out var number)
                ? orders.Where(o => o.Number == number)
                : orders.Where(o => o.Email.ToLower().Contains(q) || (o.FirstName + " " + o.LastName).ToLower().Contains(q));
        }
        var rows = await orders.OrderByDescending(o => o.Number).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
        return rows.Select(o => new OrderSummaryDto(o.Id, o.Number, o.Status, $"{o.FirstName} {o.LastName}", o.Email, o.TotalCents,
            o.Lines.Sum(l => l.Quantity), o.PaymentProvider, o.Attention, o.CreatedAt)).ToList();
    }

    /// <summary>For gateways that identify the order only by their own checkout id.</summary>
    public async Task<Guid?> FindByPaymentReferenceAsync(string provider, string reference, CancellationToken ct = default) =>
        await db.Orders.AsNoTracking().Where(o => o.PaymentProvider == provider && o.PaymentReference == reference)
            .Select(o => (Guid?)o.Id).FirstOrDefaultAsync(ct);

    public async Task SetPaymentReferenceAsync(Guid id, string reference, CancellationToken ct = default)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return;
        order.SetPaymentReference(reference, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A verified payment notification from a gateway. Safe to call any number of times for the same event:
    /// the (provider, event id) pair is stored with a unique index, and paying a paid order changes nothing.
    /// </summary>
    public async Task<PaymentRecordResult> RecordPaymentAsync(Guid orderId, string provider, string externalId, long amountCents,
        string? reference, CancellationToken ct = default)
    {
        if (await db.PaymentEvents.AnyAsync(e => e.Provider == provider && e.ExternalId == externalId, ct)) return PaymentRecordResult.Duplicate;

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null || order.PaymentProvider != provider) return PaymentRecordResult.OrderNotFound;
        if (amountCents != order.TotalCents)
        {
            // Never mark paid on a short payment; tell the merchant so they can sort it out with the shopper.
            order.Flag($"{provider} reported a payment of R{amountCents / 100m:0.00}, but the order total is R{order.TotalCents / 100m:0.00}. Check your {provider} account.", clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return PaymentRecordResult.AmountMismatch;
        }

        var now = clock.GetUtcNow();
        db.PaymentEvents.Add(new PaymentEvent(order.Id, provider, externalId, "payment", amountCents, now));
        if (order.MarkPaid(reference, now)) db.Enqueue(new OrderPaid(tenant.RequireTenantId(), order.Id), now);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two deliveries of the same webhook raced; if the other one stored it, this is a duplicate.
            if (await IsDuplicateAsync(provider, externalId, ct)) return PaymentRecordResult.Duplicate;
            throw;
        }
        return PaymentRecordResult.Accepted;
    }

    /// <summary>Merchant confirms an EFT / bank transfer arrived.</summary>
    public async Task<(OrderDto? Order, string? Error)> MarkPaidAsync(Guid id, CancellationToken ct = default)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return (null, null);
        var now = clock.GetUtcNow();
        if (!order.MarkPaid(null, now)) return (null, "This order is already paid.");
        db.Enqueue(new OrderPaid(tenant.RequireTenantId(), order.Id), now);
        await db.SaveChangesAsync(ct);
        return (ToDto(order), null);
    }

    public async Task<(OrderDto? Order, string? Error)> FulfilAsync(Guid id, FulfilOrderRequest request, CancellationToken ct = default)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return (null, null);
        var trackingUrl = string.IsNullOrWhiteSpace(request.TrackingUrl) ? null : request.TrackingUrl.Trim();
        if (trackingUrl is not null && !(Uri.TryCreate(trackingUrl, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"))
            return (null, "The tracking link must start with https://");
        if (request.TrackingNumber?.Trim().Length > 100) return (null, "Keep the tracking number under 100 characters.");

        var now = clock.GetUtcNow();
        if (!order.Fulfil(string.IsNullOrWhiteSpace(request.TrackingNumber) ? null : request.TrackingNumber.Trim(), trackingUrl, now))
            return (null, "Only paid orders can be marked as sent.");
        db.Enqueue(new OrderFulfilled(tenant.RequireTenantId(), order.Id), now);
        await db.SaveChangesAsync(ct);
        return (ToDto(order), null);
    }

    /// <summary>
    /// Cancels the order. Returns the lines whose stock the caller must put back (empty if it was already released).
    /// The order is marked "stock released" first: if the caller then fails, we under-count stock rather than oversell.
    /// </summary>
    public async Task<(OrderDto? Order, IReadOnlyList<OrderLineDto> Release, string? Error)> CancelAsync(Guid id, string reason, CancellationToken ct = default)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return (null, [], null);
        if (!order.Cancel(reason, clock.GetUtcNow())) return (null, [], "Sent or cancelled orders can't be cancelled.");
        return (ToDto(order), await TakeStockToReleaseAsync(order, ct), null);
    }

    /// <summary>For <see cref="PaymentWindowEnded"/>: cancels the order if it is still unpaid.</summary>
    public async Task<IReadOnlyList<OrderLineDto>> ExpireIfUnpaidAsync(Guid id, CancellationToken ct = default)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null || order.Status != OrderStatus.AwaitingPayment) return [];
        var now = clock.GetUtcNow();
        if (order.PaymentDueAt > now) return []; // payment window was extended
        order.Cancel("Not paid in time", now);
        return await TakeStockToReleaseAsync(order, ct);
    }

    public async Task<bool> ClearAttentionAsync(Guid id, CancellationToken ct = default)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return false;
        order.ClearAttention(clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task<IReadOnlyList<OrderLineDto>> TakeStockToReleaseAsync(Order order, CancellationToken ct)
    {
        var release = order.StockReleased ? [] : ToDto(order).Lines;
        order.MarkStockReleased();
        await db.SaveChangesAsync(ct);
        return release;
    }

    private async Task<int> NextNumberAsync(CancellationToken ct)
    {
        var storeId = tenant.RequireTenantId();
        if (db.Database.IsNpgsql())
        {
            // One atomic statement: concurrent checkouts always get different numbers.
            // (Materialised with ToListAsync: an INSERT ... RETURNING can't be wrapped in a SELECT by EF.)
            // A failed checkout after this leaves a gap in the numbers, which is fine for orders.
            var numbers = await db.Database.SqlQuery<int>($"""
                INSERT INTO orders.order_counters ("TenantId", "LastNumber") VALUES ({storeId}, {FirstOrderNumber})
                ON CONFLICT ("TenantId") DO UPDATE SET "LastNumber" = order_counters."LastNumber" + 1
                RETURNING "LastNumber" AS "Value"
                """).ToListAsync(ct);
            return numbers.Single();
        }

        // Other providers (in-memory tests): not concurrency-safe, but numbers stay sequential.
        var counter = await db.Counters.FirstOrDefaultAsync(ct);
        if (counter is null) db.Counters.Add(counter = new OrderCounter { LastNumber = FirstOrderNumber - 1 });
        counter.LastNumber++;
        return counter.LastNumber;
    }

    private async Task<bool> IsDuplicateAsync(string provider, string externalId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        return await db.PaymentEvents.AnyAsync(e => e.Provider == provider && e.ExternalId == externalId, ct);
    }

    internal static OrderDto ToDto(Order o) => new(
        o.Id, o.Number, o.Status, o.AccessToken, o.Email, o.Phone, o.FirstName, o.LastName, o.Note,
        o.DeliveryType, o.DeliveryName, o.DeliveryEstimate,
        o.ShippingAddress is { } a ? new AddressDto(a.Line1, a.Line2, a.Suburb, a.City, a.Province, a.PostalCode) : null,
        o.PickupDetails,
        o.Lines.Select(l => new OrderLineDto(l.VariantId, l.ProductId, l.Title, l.VariantTitle, l.Sku, l.ImageUrl, l.UnitPriceCents, l.Quantity, l.TotalCents)).ToList(),
        o.SubtotalCents, o.ShippingCents, o.TotalCents, o.VatCents,
        new SellerDto(o.Seller.Name, o.Seller.LegalName, o.Seller.VatNumber, o.Seller.Address, o.Seller.Email, o.Seller.Phone),
        o.PaymentProvider, o.PaymentTestMode, o.PaymentReference, o.PaymentDueAt, o.Attention, o.TrackingNumber, o.TrackingUrl,
        o.CreatedAt, o.PaidAt, o.FulfilledAt, o.CancelledAt, o.CancelReason);
}
