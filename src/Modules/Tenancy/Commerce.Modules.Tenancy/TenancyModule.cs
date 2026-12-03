using Commerce.BuildingBlocks;
using Commerce.Modules.Tenancy.Application;
using Commerce.Modules.Tenancy.Contracts;
using Commerce.Modules.Tenancy.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Commerce.Modules.Tenancy;

public static class TenancyModule
{
    public static IServiceCollection AddTenancyModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddBuildingBlocks();
        services.AddMemoryCache();
        services.Configure<TenancyOptions>(configuration.GetSection("Tenancy"));

        services.AddDbContext<TenancyDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("Commerce"),
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", TenancyDbContext.Schema)));

        services.AddScoped<StoreService>();
        services.AddScoped<IStoreResolver, StoreResolver>();
        return services;
    }

    /// <summary>Onboarding endpoints. Phase 1 puts these behind merchant sign-in.</summary>
    public static IEndpointRouteBuilder MapTenancyEndpoints(this IEndpointRouteBuilder app)
    {
        var stores = app.MapGroup("/api/stores").WithTags("Stores");

        stores.MapGet("/availability/{subdomain}", async (string subdomain, StoreService service, CancellationToken ct) =>
            Results.Ok(await service.CheckSubdomainAsync(subdomain, ct)));

        stores.MapPost("/", async (CreateStoreRequest request, StoreService service, CancellationToken ct) =>
        {
            var (store, error) = await service.CreateStoreAsync(request, ct);
            return store is null
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["store"] = [error!] })
                : Results.Created($"/api/stores/{store.Id}", store);
        });

        stores.MapGet("/{id:guid}", async (Guid id, StoreService service, CancellationToken ct) =>
            await service.FindAsync(id, ct) is { } store ? Results.Ok(store) : Results.NotFound());

        return app;
    }
}
