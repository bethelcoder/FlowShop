using Flowshop.BuildingBlocks;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Persistence;
using Flowshop.Modules.Orders.Application;
using Flowshop.Modules.Orders.Contracts;
using Flowshop.Modules.Orders.Domain;
using Flowshop.Modules.Orders.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Flowshop.Modules.Orders;

/// <summary>Carts, orders, payment records and invoices.</summary>
public static class OrdersModule
{
    public static IServiceCollection AddOrdersModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddBuildingBlocks();
        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<OrdersDbContext>((sp, options) =>
            options.UseNpgsql(configuration.GetConnectionString("Flowshop"),
                    npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", OrdersDbContext.Schema))
                .AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
        services.AddScoped<CartService>();
        services.AddScoped<OrderService>();
        services.AddMessageType<OrderPlaced>();
        services.AddMessageType<OrderPaid>();
        services.AddMessageType<OrderFulfilled>();
        services.AddMessageType<PaymentWindowEnded>();
        return services;
    }

    /// <summary>
    /// Merchant endpoints for the current store. Cancelling puts stock back, which needs the catalogue,
    /// so the host passes that step in (this module doesn't know about products).
    /// </summary>
    public static RouteGroupBuilder MapOrdersEndpoints(this IEndpointRouteBuilder app, string readPolicy, string writePolicy,
        Func<IServiceProvider, IReadOnlyList<OrderLineDto>, CancellationToken, Task> releaseStock)
    {
        var orders = app.MapGroup("/api/orders").WithTags("Orders").RequireAuthorization(readPolicy);

        orders.MapGet("/", async (OrderStatus? status, string? q, OrderService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(status, q, 200, ct)));

        orders.MapGet("/{id:guid}", async (Guid id, OrderService service, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } order ? Results.Ok(order) : Results.NotFound());

        orders.MapGet("/{id:guid}/invoice", async (Guid id, OrderService service, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } order
                ? Results.Content(InvoiceRenderer.Render(order), "text/html; charset=utf-8")
                : Results.NotFound());

        orders.MapPost("/{id:guid}/mark-paid", async (Guid id, OrderService service, CancellationToken ct) =>
            Outcome(await service.MarkPaidAsync(id, ct))).RequireAuthorization(writePolicy);

        orders.MapPost("/{id:guid}/fulfil", async (Guid id, FulfilOrderRequest request, OrderService service, CancellationToken ct) =>
            Outcome(await service.FulfilAsync(id, request, ct)));

        orders.MapPost("/{id:guid}/cancel", async (Guid id, CancelOrderRequest request, OrderService service, IServiceProvider sp, CancellationToken ct) =>
        {
            var reason = string.IsNullOrWhiteSpace(request.Reason) ? "Cancelled by the store" : request.Reason.Trim();
            if (reason.Length > 300) reason = reason[..300];
            var (order, release, error) = await service.CancelAsync(id, reason, ct);
            if (order is not null && release.Count > 0) await releaseStock(sp, release, ct);
            return Outcome((order, error));
        }).RequireAuthorization(writePolicy);

        orders.MapPost("/{id:guid}/clear-attention", async (Guid id, OrderService service, CancellationToken ct) =>
            await service.ClearAttentionAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        return orders;
    }

    private static IResult Outcome((OrderDto? Order, string? Error) result) => result switch
    {
        ({ } order, _) => Results.Ok(order),
        (null, { } error) => Results.ValidationProblem(new Dictionary<string, string[]> { ["order"] = [error] }),
        _ => Results.NotFound(),
    };
}
