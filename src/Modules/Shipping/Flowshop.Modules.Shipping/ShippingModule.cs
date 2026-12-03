using Flowshop.BuildingBlocks;
using Flowshop.BuildingBlocks.Persistence;
using Flowshop.Modules.Shipping.Application;
using Flowshop.Modules.Shipping.Contracts;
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
        return services;
    }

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

        return group;
    }

    private static IResult ToResult((DeliveryMethodDto? Method, IReadOnlyList<string> Errors) result, bool created) =>
        result.Method is null
            ? Results.ValidationProblem(new Dictionary<string, string[]> { ["delivery"] = result.Errors.ToArray() })
            : created ? Results.Created($"/api/delivery/methods/{result.Method.Id}", result.Method) : Results.Ok(result.Method);
}
