using Flowshop.BuildingBlocks;
using Flowshop.BuildingBlocks.Persistence;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowshop.Modules.Catalog;

public static class CatalogModule
{
    public static IServiceCollection AddCatalogModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddBuildingBlocks();

        services.AddDbContext<CatalogDbContext>((sp, options) =>
            options.UseNpgsql(configuration.GetConnectionString("Flowshop"),
                    npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", CatalogDbContext.Schema))
                .AddInterceptors(sp.GetRequiredService<TenantSessionInterceptor>()));

        services.AddScoped<ProductService>();
        return services;
    }

    /// <summary>
    /// Merchant admin endpoints. The host must set the store before these run and applies
    /// authorization to the returned group (the module doesn't know who the user is).
    /// </summary>
    public static RouteGroupBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var products = app.MapGroup("/api/catalog/products").WithTags("Catalog");

        products.MapGet("/", async (ProductService service, CancellationToken ct) =>
            Results.Ok(await service.ListPublishedAsync(250, ct)));

        products.MapPost("/", async (CreateProductRequest request, ProductService service, CancellationToken ct) =>
        {
            var (product, error) = await service.CreateAsync(request, ct);
            return product is null
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["product"] = [error!] })
                : Results.Created($"/api/catalog/products/{product.Handle}", product);
        });

        products.MapGet("/{handle}", async (string handle, ProductService service, CancellationToken ct) =>
            await service.FindByHandleAsync(handle, ct) is { } product ? Results.Ok(product) : Results.NotFound());

        return products;
    }
}
