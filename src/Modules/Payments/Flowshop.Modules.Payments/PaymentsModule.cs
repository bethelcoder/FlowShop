using Flowshop.BuildingBlocks;
using Flowshop.BuildingBlocks.Persistence;
using Flowshop.Modules.Payments.Application;
using Flowshop.Modules.Payments.Contracts;
using Flowshop.Modules.Payments.Domain;
using Flowshop.Modules.Payments.Gateways;
using Flowshop.Modules.Payments.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Flowshop.Modules.Payments;

public static class PaymentsModule
{
    public static IServiceCollection AddPaymentsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddBuildingBlocks();
        services.TryAddSingleton(TimeProvider.System);
        services.AddDataProtection();
        services.AddDbContext<PaymentsDbContext>((sp, options) =>
            options.UseNpgsql(configuration.GetConnectionString("Flowshop"),
                    npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", PaymentsDbContext.Schema))
                .AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));
        services.AddScoped<PaymentMethodService>();
        services.Configure<PaymentsOptions>(configuration.GetSection("Payments"));
        services.AddHttpClient("payments", c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<PayFastGateway>();
        services.AddScoped<YocoGateway>();
        services.AddScoped<OzowGateway>();
        services.AddScoped<PaymentGateways>();
        return services;
    }

    /// <summary>
    /// Store-scoped endpoints. The host sets the store first and passes the policy names to use,
    /// so this module stays independent of the Identity module.
    /// </summary>
    public static RouteGroupBuilder MapPaymentsEndpoints(this IEndpointRouteBuilder app, string readPolicy, string writePolicy)
    {
        var group = app.MapGroup("/api/payments").WithTags("Payments").RequireAuthorization(readPolicy);

        group.MapGet("/providers", () => Results.Ok(Providers.All));

        group.MapGet("/methods", async (PaymentMethodService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(ct)));

        group.MapPut("/methods/{provider}", async (PaymentProvider provider, ConnectPaymentRequest request,
            PaymentMethodService service, CancellationToken ct) =>
        {
            var (method, errors) = await service.ConnectAsync(provider, request, ct);
            return method is null
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["fields"] = errors.ToArray() })
                : Results.Ok(method);
        }).RequireAuthorization(writePolicy);

        group.MapDelete("/methods/{provider}", async (PaymentProvider provider, PaymentMethodService service, CancellationToken ct) =>
            await service.DisconnectAsync(provider, ct) ? Results.NoContent() : Results.NotFound())
            .RequireAuthorization(writePolicy);

        return group;
    }
}
