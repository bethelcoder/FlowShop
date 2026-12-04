using Flowshop.BuildingBlocks;
using Flowshop.BuildingBlocks.Persistence;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Domain;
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
        services.AddScoped<CollectionService>();
        services.AddScoped<InventoryService>();
        services.AddScoped<Application.Import.ProductImportService>();
        return services;
    }

    /// <summary>
    /// Merchant admin endpoints under /api/catalog. The host must set the store before these run and applies
    /// authorization to the returned group (the module doesn't know who the user is).
    /// </summary>
    public static RouteGroupBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var catalog = app.MapGroup("/api/catalog").WithTags("Catalog");
        var products = catalog.MapGroup("/products");

        products.MapGet("/", async (ProductStatus? status, string? q, ProductService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(status, q, 500, ct)));

        products.MapGet("/{id:guid}", async (Guid id, ProductService service, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } product ? Results.Ok(product) : Results.NotFound());

        products.MapPost("/", async (CreateProductRequest request, ProductService service, CancellationToken ct) =>
        {
            var (product, errors) = await service.CreateAsync(request, ct);
            return product is null ? Invalid("product", errors) : Results.Created($"/api/catalog/products/{product.Id}", product);
        });

        products.MapPut("/{id:guid}", async (Guid id, CreateProductRequest request, ProductService service, CancellationToken ct) =>
        {
            var (product, errors) = await service.UpdateAsync(id, request, ct);
            if (product is not null) return Results.Ok(product);
            return errors is ["Product not found."] ? Results.NotFound() : Invalid("product", errors);
        });

        products.MapDelete("/{id:guid}", async (Guid id, ProductService service, CancellationToken ct) =>
            await service.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        var collections = catalog.MapGroup("/collections");

        collections.MapGet("/", async (CollectionService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct)));

        collections.MapGet("/{id:guid}", async (Guid id, CollectionService service, CancellationToken ct) =>
            await service.GetAsync(id, ct) is { } collection ? Results.Ok(collection) : Results.NotFound());

        collections.MapPost("/", async (SaveCollectionRequest request, CollectionService service, CancellationToken ct) =>
        {
            var (collection, errors) = await service.SaveAsync(null, request, ct);
            return collection is null ? Invalid("collection", errors) : Results.Created($"/api/catalog/collections/{collection.Id}", collection);
        });

        collections.MapPut("/{id:guid}", async (Guid id, SaveCollectionRequest request, CollectionService service, CancellationToken ct) =>
        {
            var (collection, errors) = await service.SaveAsync(id, request, ct);
            if (collection is not null) return Results.Ok(collection);
            return errors is ["Collection not found."] ? Results.NotFound() : Invalid("collection", errors);
        });

        collections.MapDelete("/{id:guid}", async (Guid id, CollectionService service, CancellationToken ct) =>
            await service.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        return catalog;
    }

    private static IResult Invalid(string key, IReadOnlyList<string> errors) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [key] = errors.ToArray() });
}
