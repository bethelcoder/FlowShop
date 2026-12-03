using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Domain;
using Flowshop.Modules.Catalog.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Catalog.Application;

/// <summary>All reads and writes are scoped to the current store by CatalogDbContext.</summary>
public sealed class ProductService(CatalogDbContext db)
{
    public async Task<(ProductDto? Product, string? Error)> CreateAsync(CreateProductRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Title)) return (null, "A product needs a title.");
        if (request.PriceCents < 0) return (null, "Price can't be negative.");

        var product = new Product(request.Title, request.PriceCents, request.Description, request.ImageUrl);
        if (!string.IsNullOrWhiteSpace(request.Handle)) product.UseHandle(request.Handle);

        if (await db.Products.AnyAsync(p => p.Handle == product.Handle, ct))
            return (null, $"Another product already uses the address '{product.Handle}'.");

        db.Products.Add(product);
        await db.SaveChangesAsync(ct);
        return (ToDto(product), null);
    }

    public async Task<IReadOnlyList<ProductDto>> ListPublishedAsync(int take = 50, CancellationToken ct = default) =>
        await db.Products.AsNoTracking()
            .Where(p => p.Published)
            .OrderByDescending(p => p.CreatedAt)
            .Take(Math.Clamp(take, 1, 250))
            .Select(p => new ProductDto(p.Id, p.Title, p.Handle, p.Description, p.PriceCents, p.CompareAtPriceCents, p.ImageUrl))
            .ToListAsync(ct);

    public async Task<ProductDto?> FindByHandleAsync(string handle, CancellationToken ct = default)
    {
        var product = await db.Products.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Handle == handle && p.Published, ct);
        return product is null ? null : ToDto(product);
    }

    private static ProductDto ToDto(Product p) =>
        new(p.Id, p.Title, p.Handle, p.Description, p.PriceCents, p.CompareAtPriceCents, p.ImageUrl);
}
