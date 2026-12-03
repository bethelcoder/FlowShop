using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Domain;
using Flowshop.Modules.Catalog.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Catalog.Application;

/// <summary>All reads and writes are scoped to the current store by CatalogDbContext.</summary>
public sealed class CatalogOptions
{
    /// <summary>Product images must start with this (our own storage/CDN). Empty = any https URL.</summary>
    public string? ImageUrlPrefix { get; set; }
}

public sealed class ProductService(CatalogDbContext db, IOptions<CatalogOptions> options)
{
    public async Task<(ProductDto? Product, string? Error)> CreateAsync(CreateProductRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Title)) return (null, "A product needs a title.");
        if (request.PriceCents < 0) return (null, "Price can't be negative.");
        if (request.ImageUrl is { Length: > 0 } image && !IsAllowedImage(image)) return (null, "Upload the product photo instead of linking to it.");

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

    /// <summary>All products, published or not (for the onboarding checklist).</summary>
    public Task<int> CountAsync(CancellationToken ct = default) => db.Products.CountAsync(ct);

    private bool IsAllowedImage(string url)
    {
        var prefix = options.Value.ImageUrlPrefix;
        if (!string.IsNullOrEmpty(prefix)) return url.StartsWith(prefix.TrimEnd('/') + "/", StringComparison.Ordinal);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    }

    public async Task<ProductDto?> FindByHandleAsync(string handle, CancellationToken ct = default)
    {
        var product = await db.Products.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Handle == handle && p.Published, ct);
        return product is null ? null : ToDto(product);
    }

    private static ProductDto ToDto(Product p) =>
        new(p.Id, p.Title, p.Handle, p.Description, p.PriceCents, p.CompareAtPriceCents, p.ImageUrl);
}
