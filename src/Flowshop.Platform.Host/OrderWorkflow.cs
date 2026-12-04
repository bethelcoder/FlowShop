using System.Globalization;
using System.Security.Claims;
using System.Text;
using Flowshop.BuildingBlocks.Email;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Storefront;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Identity.Application;
using Flowshop.Modules.Identity.Authorization;
using Flowshop.Modules.Identity.Domain;
using Flowshop.Modules.Orders.Application;
using Flowshop.Modules.Orders.Contracts;
using Flowshop.Modules.Orders.Persistence;
using Flowshop.Modules.Payments.Domain;
using Flowshop.Modules.Payments.Gateways;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Options;

namespace Flowshop.Platform.Host;

public sealed record BusinessDetailsRequest(string? LegalName, string? VatNumber, string? Address, string? Email, string? Phone);

/// <summary>
/// Glue between Orders, Catalog, Payments and Identity, which never reference each other:
/// payment webhooks, order emails, the payment deadline, stock release and the store's business details.
/// </summary>
public static class OrderWorkflow
{
    public const int MaxWebhookBytes = 64 * 1024;

    public static IServiceCollection AddOrderWorkflow(this IServiceCollection services)
    {
        services.AddScoped<OrderMail>();
        services.AddMessageHandler<OrderPlaced, OrderPlacedHandler>();
        services.AddMessageHandler<OrderPaid, OrderPaidHandler>();
        services.AddMessageHandler<OrderFulfilled, OrderFulfilledHandler>();
        services.AddMessageHandler<PaymentWindowEnded, PaymentWindowEndedHandler>();
        services.AddOutboxProcessor<OrdersDbContext>();
        return services;
    }

    public static Task ReleaseStockAsync(IServiceProvider sp, IReadOnlyList<OrderLineDto> lines, CancellationToken ct) =>
        sp.GetRequiredService<InventoryService>().ReleaseAsync(lines.Select(l => new StockLine(l.VariantId, l.Quantity)).ToList(), ct);

    public static IEndpointRouteBuilder MapOrderWorkflowEndpoints(this IEndpointRouteBuilder app)
    {
        // Payment gateways call this. Nothing in the request is trusted until the gateway's signature
        // (and for PayFast, PayFast's own server) confirms it; amounts are checked against the order.
        app.MapPost("/api/webhooks/{provider}/{storeId:guid}", async (string provider, Guid storeId, HttpContext http,
            StoreService stores, TenantContext tenant, PaymentGateways gateways, OrderService orders, ILoggerFactory loggers) =>
        {
            var log = loggers.CreateLogger("Flowshop.Webhooks");
            var ct = http.RequestAborted;
            if (!Enum.TryParse<PaymentProvider>(provider, ignoreCase: true, out var kind) || !Enum.IsDefined(kind)) return Results.NotFound();
            if (http.Request.ContentLength > MaxWebhookBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (await stores.FindAsync(storeId, ct) is null) return Results.NotFound();
            tenant.SetTenant(storeId);

            var body = await ReadBodyAsync(http.Request, ct);
            if (body is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var headers = http.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
            var verified = await gateways.VerifyAsync(kind, new IncomingNotification(body, headers, http.Connection.RemoteIpAddress?.ToString()), ct);

            switch (verified.Outcome)
            {
                case NotificationOutcome.Rejected:
                    log.LogWarning("Rejected {Provider} notification for store {Store}: {Reason}", kind, storeId, verified.Reason);
                    return Results.BadRequest();
                case NotificationOutcome.NotPaid:
                    log.LogInformation("{Provider} notification for store {Store} needs no action: {Reason}", kind, storeId, verified.Reason);
                    return Results.Ok();
            }

            var orderId = verified.OrderId;
            if (orderId is null && verified.CheckoutReference is { } reference)
                orderId = await orders.FindByPaymentReferenceAsync(kind.ToString(), reference, ct);
            if (orderId is null || verified.ExternalId is null)
            {
                log.LogWarning("{Provider} payment for store {Store} doesn't match an order", kind, storeId);
                return Results.Ok(); // nothing to retry
            }

            var result = await orders.RecordPaymentAsync(orderId.Value, kind.ToString(), verified.ExternalId, verified.AmountCents, verified.PaymentReference, ct);
            if (result is PaymentRecordResult.AmountMismatch or PaymentRecordResult.OrderNotFound)
                log.LogError("{Provider} payment {External} for order {Order} not accepted: {Result}", kind, verified.ExternalId, orderId, result);
            else
                log.LogInformation("{Provider} payment for order {Order}: {Result}", kind, orderId, result);
            return Results.Ok();
        })
        .WithTags("Webhooks")
        .AllowAnonymous()
        .DisableAntiforgery();

        // Who the store sells as: printed on invoices (a VAT number makes them tax invoices).
        var details = app.MapGroup("/api/store/details").WithTags("Store").RequireAuthorization(StorePolicies.Member);
        details.MapGet("/", async (ClaimsPrincipal user, StoreService stores, CancellationToken ct) =>
            await stores.FindAsync(user.CurrentStoreId()!.Value, ct) is { } store
                ? Results.Ok(store.Business ?? new BusinessDetails(null, null, null, null, null))
                : Results.NotFound());
        details.MapPut("/", async (BusinessDetailsRequest request, ClaimsPrincipal user, StoreService stores, IOutputCacheStore pages, CancellationToken ct) =>
        {
            var storeId = user.CurrentStoreId()!.Value;
            var (store, errors) = await stores.UpdateBusinessDetailsAsync(storeId,
                new BusinessDetails(request.LegalName, request.VatNumber, request.Address, request.Email, request.Phone), ct);
            if (store is null && errors.Count == 0) return Results.NotFound();
            if (store is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["details"] = errors.ToArray() });
            await pages.EvictByTagAsync(StorefrontPages.Tag(storeId), ct);
            return Results.Ok(store.Business);
        }).RequireAuthorization(StorePolicies.Admin);

        return app;
    }

    private static async Task<string?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        var buffer = new byte[MaxWebhookBytes + 1];
        var total = 0;
        int read;
        while ((read = await request.Body.ReadAsync(buffer.AsMemory(total), ct)) > 0)
        {
            total += read;
            if (total > MaxWebhookBytes) return null;
        }
        return Encoding.UTF8.GetString(buffer, 0, total);
    }
}

/// <summary>Shared bits for the order emails. Each handler runs in its own scope and sets the store first.</summary>
public sealed class OrderMail(
    TenantContext tenant,
    OrderService orders,
    OrdersDbContext db,
    StoreService stores,
    MembershipService memberships,
    TimeProvider clock,
    IOptions<StorefrontOptions> storefront,
    IConfiguration configuration)
{
    public OrderService Orders => orders;

    public async Task<(OrderDto Order, StoreInfo Store)?> LoadAsync(Guid storeId, Guid orderId, CancellationToken ct)
    {
        tenant.SetTenant(storeId);
        var store = await stores.FindAsync(storeId, ct);
        var order = await orders.GetAsync(orderId, ct);
        return store is null || order is null ? null : (order, store);
    }

    public string OrderUrl(StoreInfo store, OrderDto order) => $"{storefront.Value.UrlFor(store.Subdomain)}/orders/{order.AccessToken}";

    public string DashboardUrl(OrderDto order) => $"{(configuration["PlatformWebOrigin"] ?? "http://localhost:3000").TrimEnd('/')}/orders/{order.Id}";

    public void ToShopper(StoreInfo store, OrderDto order, string subject, IEnumerable<string> paragraphs, string button = "View your order") =>
        db.Enqueue(EmailLayout.Build(order.Email, $"{subject} – {store.Name}", paragraphs, button, OrderUrl(store, order)), clock.GetUtcNow());

    public async Task ToMerchantAsync(StoreInfo store, OrderDto order, string subject, IEnumerable<string> paragraphs, CancellationToken ct)
    {
        var members = await memberships.ListMembersAsync(store.Id, ct);
        var lines = paragraphs.ToList();
        foreach (var member in members.Where(m => m.Role is StoreRole.Owner or StoreRole.Admin))
            db.Enqueue(EmailLayout.Build(member.Email, subject, lines, "Open the order", DashboardUrl(order)), clock.GetUtcNow());
    }

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public static string Money(long cents) => InvoiceRenderer.Money(cents);

    public static IEnumerable<string> Items(OrderDto order) =>
        order.Lines.Select(l => $"{l.Quantity} × {l.Title}{(l.VariantTitle is { Length: > 0 } v ? $" ({v})" : "")}: {Money(l.TotalCents)}")
            .Append($"Delivery ({order.DeliveryName}): {(order.ShippingCents == 0 ? "Free" : Money(order.ShippingCents))}")
            .Append($"Total: {Money(order.TotalCents)}");
}

/// <summary>Bank-transfer orders: send the shopper the bank details and tell the merchant to watch for the EFT.</summary>
public sealed class OrderPlacedHandler(OrderMail mail, PaymentGateways gateways) : IMessageHandler<OrderPlaced>
{
    public async Task HandleAsync(OrderPlaced message, CancellationToken ct)
    {
        if (await mail.LoadAsync(message.StoreId, message.OrderId, ct) is not (var order, var store)) return;
        if (order.PaymentProvider != nameof(PaymentProvider.BankTransfer)) return; // gateways: we email once paid

        var start = await gateways.StartAsync(PaymentProvider.BankTransfer, new PaymentRequest(store.Id, order.Id, order.Number, order.TotalCents,
            "", order.Email, order.FirstName, order.LastName, order.Phone, "", ""), ct);
        var due = order.PaymentDueAt is { } d ? InvoiceRenderer.ToLocal(d).ToString("dddd d MMMM 'at' HH:mm", CultureInfo.InvariantCulture) : "soon";
        mail.ToShopper(store, order, $"Order #{order.Number}: payment details",
            new[] { $"Hi {order.FirstName}, thanks for your order! Please pay {OrderMail.Money(order.TotalCents)} by EFT before {due}, or the order is cancelled." }
                .Concat((start.Fields ?? []).Select(f => $"{f.Key}: {f.Value}"))
                .Append("Your order:")
                .Concat(OrderMail.Items(order)));
        await mail.ToMerchantAsync(store, order, $"New order #{order.Number} (awaiting EFT)",
        [
            $"{order.CustomerName} ordered {order.ItemCount} item(s) for {OrderMail.Money(order.TotalCents)} and will pay by bank transfer.",
            "When the money shows in your account, open the order and mark it as paid.",
        ], ct);
        await mail.SaveAsync(ct);
    }
}

public sealed class OrderPaidHandler(OrderMail mail) : IMessageHandler<OrderPaid>
{
    public async Task HandleAsync(OrderPaid message, CancellationToken ct)
    {
        if (await mail.LoadAsync(message.StoreId, message.OrderId, ct) is not (var order, var store)) return;
        mail.ToShopper(store, order, $"Order #{order.Number} confirmed",
            new[] { $"Hi {order.FirstName}, we've received your payment. Thank you!", $"We'll let you know when your order is on its way ({order.DeliveryName})." }
                .Concat(OrderMail.Items(order)));
        await mail.ToMerchantAsync(store, order, $"New order #{order.Number}: {OrderMail.Money(order.TotalCents)} paid",
            new[] { $"{order.CustomerName} ({order.Email}, {order.Phone}) paid {OrderMail.Money(order.TotalCents)}." }
                .Concat(order.Attention is null ? [] : [$"Needs attention: {order.Attention}"])
                .Concat(OrderMail.Items(order)), ct);
        await mail.SaveAsync(ct);
    }
}

public sealed class OrderFulfilledHandler(OrderMail mail) : IMessageHandler<OrderFulfilled>
{
    public async Task HandleAsync(OrderFulfilled message, CancellationToken ct)
    {
        if (await mail.LoadAsync(message.StoreId, message.OrderId, ct) is not (var order, var store)) return;
        var lines = new List<string> { $"Hi {order.FirstName}, your order #{order.Number} is on its way ({order.DeliveryName})." };
        if (order.TrackingNumber is { } number) lines.Add($"Tracking number: {number}");
        if (order.TrackingUrl is { } url) lines.Add($"Track it here: {url}");
        mail.ToShopper(store, order, $"Order #{order.Number} is on its way", lines);
        await mail.SaveAsync(ct);
    }
}

/// <summary>The payment deadline passed: cancel the unpaid order and put its stock back.</summary>
public sealed class PaymentWindowEndedHandler(OrderMail mail, IOutputCacheStore pages, IServiceProvider services) : IMessageHandler<PaymentWindowEnded>
{
    public async Task HandleAsync(PaymentWindowEnded message, CancellationToken ct)
    {
        if (await mail.LoadAsync(message.StoreId, message.OrderId, ct) is not (_, var store)) return;
        var release = await mail.Orders.ExpireIfUnpaidAsync(message.OrderId, ct);
        if (release.Count == 0) return; // paid, already cancelled, or the window was extended
        await OrderWorkflow.ReleaseStockAsync(services, release, ct);
        await pages.EvictByTagAsync(StorefrontPages.Tag(store.Id), ct);

        var order = (await mail.Orders.GetAsync(message.OrderId, ct))!;
        mail.ToShopper(store, order, $"Order #{order.Number} cancelled",
            [$"Hi {order.FirstName}, we didn't receive payment for order #{order.Number} in time, so it has been cancelled.", "If you still want these items, you're welcome to order again."],
            "Visit the store");
        await mail.SaveAsync(ct);
    }
}
