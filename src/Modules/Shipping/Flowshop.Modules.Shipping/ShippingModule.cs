using Flowshop.BuildingBlocks;
using Flowshop.BuildingBlocks.Persistence;
using Flowshop.Modules.Shipping.Application;
using Flowshop.Modules.Shipping.Contracts;
using Flowshop.Modules.Shipping.Couriers;
using Flowshop.Modules.Shipping.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Flowshop.Modules.Shipping;

public static class ShippingModule
{
    public static IServiceCollection AddShippingModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddBuildingBlocks();
        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<ShippingDbContext>((sp, options) =>
            options.UseNpgsql(configuration.GetConnectionString("Flowshop"),
                    npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", ShippingDbContext.Schema))
                .AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
        services.AddScoped<DeliveryMethodService>();
        services.AddScoped<ShippingSettingsService>();
        services.AddScoped<CourierQuoteService>();
        services.AddDataProtection();
        services.AddOptions<ShippingOptions>().Bind(configuration.GetSection(ShippingOptions.Section));
        services.AddHttpClient<IBobGoClient, BobGoClient>(BobGoClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
        return services;
    }

    /// <summary>Rate limiter policy name the host must register (quotes call an external API).</summary>
    public const string QuoteRateLimit = "courier-quotes";

    /// <summary>Store-scoped endpoints; the host passes the policies (see PaymentsModule).</summary>
    public static RouteGroupBuilder MapShippingEndpoints(this IEndpointRouteBuilder app, string readPolicy, string writePolicy)
    {
        var group = app.MapGroup("/api/delivery/methods").WithTags("Delivery").RequireAuthorization(readPolicy);

        group.MapGet("/", async (DeliveryMethodService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct)));

        group.MapPost("/", async (SaveDeliveryMethodRequest request, DeliveryMethodService service, CancellationToken ct) =>
            ToResult(await service.SaveAsync(null, request, ct), created: true)).RequireAuthorization(writePolicy);

        group.MapPut("/{id:guid}", async (Guid id, SaveDeliveryMethodRequest request, DeliveryMethodService service, CancellationToken ct) =>
            ToResult(await service.SaveAsync(id, request, ct), created: false)).RequireAuthorization(writePolicy);

        group.MapDelete("/{id:guid}", async (Guid id, DeliveryMethodService service, CancellationToken ct) =>
            await service.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound()).RequireAuthorization(writePolicy);

        var settings = app.MapGroup("/api/delivery/settings").WithTags("Delivery").RequireAuthorization(readPolicy);
        settings.MapGet("/", async (ShippingSettingsService service, CancellationToken ct) => Results.Ok(await service.GetAsync(ct)));
        settings.MapPut("/", async (SaveShippingSettingsRequest request, ShippingSettingsService service, CancellationToken ct) =>
        {
            var (saved, errors) = await service.SaveAsync(request, ct);
            return saved is null ? Results.ValidationProblem(new Dictionary<string, string[]> { ["settings"] = errors.ToArray() }) : Results.Ok(saved);
        }).RequireAuthorization(writePolicy);

        // "Test": live prices for a sample parcel, so merchants see their Bob Go setup working before shoppers do.
        settings.MapPost("/test-quote", async (QuoteAddress to, ShippingSettingsService service, CourierQuoteService quotes, CancellationToken ct) =>
        {
            var current = await service.GetAsync(ct);
            if (!current.BobGoConnected || current.ShipFrom is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["settings"] = ["Connect Bob Go and add your collection address first."] });
            var probe = new DeliveryMethodDto(Guid.Empty, Domain.DeliveryKind.Courier, "Courier", 0, null, null, null, true, Domain.DeliveryProvider.BobGo);
            var result = await quotes.QuoteAsync(probe, to, [new QuoteItem("Sample parcel", 50_000, 1, null)], ct);
            return result.Fallback
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["settings"] = [result.Problem ?? "Bob Go couldn't be reached."] })
                : Results.Ok(result);
        }).RequireAuthorization(writePolicy).RequireRateLimiting(QuoteRateLimit);

        return group;
    }

    private static IResult ToResult((DeliveryMethodDto? Method, IReadOnlyList<string> Errors) result, bool created) =>
        result.Method is null
            ? Results.ValidationProblem(new Dictionary<string, string[]> { ["delivery"] = result.Errors.ToArray() })
            : created ? Results.Created($"/api/delivery/methods/{result.Method.Id}", result.Method) : Results.Ok(result.Method);
}
