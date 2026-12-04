using Flowshop.BuildingBlocks;
using Flowshop.BuildingBlocks.Caching;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Tenancy.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowshop.Modules.Tenancy;

public static class TenancyModule
{
    public static IServiceCollection AddTenancyModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddBuildingBlocks();
        services.AddHybridCache(); // no-op if the host already configured it (Redis-backed)
        services.TryAddSingleton<ICacheInvalidator, LocalCacheInvalidator>();
        services.AddSingleton(TimeProvider.System);
        services.Configure<TenancyOptions>(configuration.GetSection("Tenancy"));

        services.AddDbContext<TenancyDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("Flowshop"),
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", TenancyDbContext.Schema)));

        services.AddScoped<StoreService>();
        services.AddScoped<IStoreResolver, StoreResolver>();
        services.AddScoped<DomainService>();
        services.TryAddSingleton<IDomainDns, DomainDns>();
        services.AddMessageType<StoreWentLive>();
        services.AddMessageType<CheckDomain>();
        return services;
    }

    /// <summary>Onboarding endpoints. Phase 1 puts these behind merchant sign-in.</summary>
    public static IEndpointRouteBuilder MapTenancyEndpoints(this IEndpointRouteBuilder app)
    {
        var stores = app.MapGroup("/api/stores").WithTags("Stores");

        // Public: used by the sign-up form before the merchant has an account.
        stores.MapGet("/availability/{subdomain}", async (string subdomain, StoreService service, CancellationToken ct) =>
            Results.Ok(await service.CheckSubdomainAsync(subdomain, ct)));

        // Creating stores and listing a merchant's stores need the signed-in user and their
        // memberships, so the Platform host composes those endpoints with the Identity module.
        return app;
    }
}
