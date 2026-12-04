using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Domain;
using Flowshop.Modules.Catalog.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Catalog.Application;

public sealed class CatalogOptions
{
    /// <summary>Product images must start with this (our own storage/CDN). Empty = any https URL.</summary>
    public string? ImageUrlPrefix { get; set; }

    public bool IsAllowedImage(string url)
    {
        if (!string.IsNullOrEmpty(ImageUrlPrefix)) return url.StartsWith(ImageUrlPrefix.TrimEnd('/') + "/", StringComparison.Ordinal);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    }
}

/// <summary>Products and their variants. Every read and write is scoped to the current store by CatalogDbContext.</summary>
public sealed class ProductService(CatalogDbContext db, IOptions<CatalogOptions> options)
{
    public const int MaxImages = 10;
    public const int MaxVariants = 100;
    public const long MaxPriceCents = 100_000_000; // R1 million
    public const int MaxWeightGrams = 1_000_000; // 1,000 kg

    // ---------------- merchant: write ----------------

    public async Task<(ProductDto? Product, IReadOnlyList<string> Errors)> CreateAsync(CreateProductRequest request, CancellationToken ct = default) =>
        await CreateAsync(request, beforeSave: null, ct);

    /// <param name="beforeSave">Runs just before saving, so anything it queues (e.g. an outbox message) is saved with the product.</param>
    internal async Task<(ProductDto? Product, IReadOnlyList<string> Errors)> CreateAsync(CreateProductRequest request,
        Action<Product>? beforeSave, CancellationToken ct)
    {
        var (input, errors) = Normalize(request);
        if (errors.Count > 0) return (null, errors);

        var product = new Product(request.Title, input.Variants.Min(v => v.PriceCents));
        if (!string.IsNullOrWhiteSpace(request.Handle)) product.UseHandle(request.Handle);
        if (await db.Products.AnyAsync(p => p.Handle == product.Handle, ct))
            return (null, [$"Another product already uses the address '{product.Handle}'. Choose a different URL handle."]);

        product.Update(request.Title, Clean(request.Description), request.Status ?? ProductStatus.Active,
            Clean(request.SeoTitle), Clean(request.SeoDescription), input.Images, input.Options, DateTimeOffset.UtcNow);
        product.UseWeight(request.WeightGrams);
        db.Products.Add(product);
        SyncVariants(product, input.Variants);

        if (request.CollectionIds is not null)
        {
            var linkErrors = await SyncCollectionsAsync(product.Id, request.CollectionIds, ct);
            if (linkErrors is not null) return (null, [linkErrors]);
        }

        beforeSave?.Invoke(product);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(product.Id, ct), []);
    }

    /// <summary>The problems <see cref="CreateAsync(CreateProductRequest, CancellationToken)"/> would report, without saving.</summary>
    internal IReadOnlyList<string> Validate(CreateProductRequest request) => Normalize(request).Errors;

    /// <summary>Adds photos that are already in our storage (see <see cref="CopyProductImages"/>). False if the product is gone.</summary>
    public async Task<bool> AddImagesAsync(Guid productId, IReadOnlyList<ProductImageDto> images, CancellationToken ct = default)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (product is null) return false;
        if (images.Any(i => !options.Value.IsAllowedImage(i.Url))) throw new InvalidOperationException("Only images in our own storage can be added.");
        product.AddImages(images.Select(i => new ProductImage { Url = i.Url, Alt = Clean(i.Alt) }), MaxImages, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<(ProductDto? Product, IReadOnlyList<string> Errors)> UpdateAsync(Guid id, CreateProductRequest request, CancellationToken ct = default)
    {
        var product = await db.Products.Include(p => p.Variants).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (product is null) return (null, ["Product not found."]);

        var (input, errors) = Normalize(request);
        if (errors.Count > 0) return (null, errors);

        if (!string.IsNullOrWhiteSpace(request.Handle) && Product.ToHandle(request.Handle) != product.Handle)
        {
            var handle = Product.ToHandle(request.Handle);
            if (await db.Products.AnyAsync(p => p.Handle == handle && p.Id != id, ct))
                return (null, [$"Another product already uses the address '{handle}'."]);
            product.UseHandle(handle);
        }

        // Variant ids must belong to this product: never let a request adopt another product's variant.
        var unknown = input.Variants.Where(v => v.Id is { } vid && product.Variants.All(e => e.Id != vid)).ToList();
        if (unknown.Count > 0) return (null, ["One of the variants doesn't belong to this product. Reload and try again."]);

        product.Update(request.Title, Clean(request.Description), request.Status ?? product.Status,
            Clean(request.SeoTitle), Clean(request.SeoDescription), input.Images, input.Options, DateTimeOffset.UtcNow);
        product.UseWeight(request.WeightGrams);
        SyncVariants(product, input.Variants);

        if (request.CollectionIds is not null)
        {
            var linkErrors = await SyncCollectionsAsync(product.Id, request.CollectionIds, ct);
            if (linkErrors is not null) return (null, [linkErrors]);
        }

        await db.SaveChangesAsync(ct);
        return (await GetAsync(product.Id, ct), []);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (product is null) return false;
        db.Products.Remove(product); // variants and collection links cascade; orders keep their own snapshot
        await db.SaveChangesAsync(ct);
        return true;
    }

    // ---------------- merchant: read ----------------

    public async Task<ProductDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var product = await db.Products.AsNoTracking().Include(p => p.Variants).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (product is null) return null;
        var collections = await db.CollectionProducts.AsNoTracking().Where(cp => cp.ProductId == id).Select(cp => cp.CollectionId).ToListAsync(ct);
        return ToDto(product, collections);
    }

    public async Task<IReadOnlyList<ProductSummaryDto>> ListAsync(ProductStatus? status = null, string? query = null, int take = 250, CancellationToken ct = default)
    {
        var products = db.Products.AsNoTracking();
        if (status is { } s) products = products.Where(p => p.Status == s);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim().ToLower();
            products = products.Where(p => p.Title.ToLower().Contains(q));
        }
        return await Summaries(products.OrderByDescending(p => p.CreatedAt).Take(Math.Clamp(take, 1, 500))).ToListAsync(ct);
    }

    /// <summary>All products, any status (for the onboarding checklist).</summary>
    public Task<int> CountAsync(CancellationToken ct = default) => db.Products.CountAsync(ct);

    // ---------------- storefront ----------------

    public async Task<IReadOnlyList<ProductSummaryDto>> ListPublishedAsync(int take = 50, int skip = 0, CancellationToken ct = default) =>
        await Summaries(db.Products.AsNoTracking()
                .Where(p => p.Status == ProductStatus.Active)
                .OrderByDescending(p => p.CreatedAt)
                .Skip(Math.Max(0, skip))
                .Take(Math.Clamp(take, 1, 250)))
            .ToListAsync(ct);

    public Task<int> CountPublishedAsync(CancellationToken ct = default) =>
        db.Products.CountAsync(p => p.Status == ProductStatus.Active, ct);

    public async Task<ProductDto?> FindByHandleAsync(string handle, CancellationToken ct = default)
    {
        var product = await db.Products.AsNoTracking().Include(p => p.Variants)
            .FirstOrDefaultAsync(p => p.Handle == handle && p.Status == ProductStatus.Active, ct);
        return product is null ? null : ToDto(product, []);
    }

    /// <summary>Simple title/description search. (Postgres full-text or Meilisearch can replace this later.)</summary>
    public async Task<IReadOnlyList<ProductSummaryDto>> SearchAsync(string query, int take = 48, CancellationToken ct = default)
    {
        var q = query.Trim().ToLower();
        if (q.Length == 0) return [];
        if (q.Length > 100) q = q[..100];
        return await Summaries(db.Products.AsNoTracking()
                .Where(p => p.Status == ProductStatus.Active
                            && (p.Title.ToLower().Contains(q) || (p.Description != null && p.Description.ToLower().Contains(q))))
                .OrderBy(p => p.Title)
                .Take(Math.Clamp(take, 1, 100)))
            .ToListAsync(ct);
    }

    /// <summary>Current price and stock of variants that can be bought right now (active products only).</summary>
    public async Task<IReadOnlyList<SellableVariant>> GetSellableAsync(IEnumerable<Guid> variantIds, CancellationToken ct = default)
    {
        var ids = variantIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await (from v in db.Variants.AsNoTracking()
                          join p in db.Products.AsNoTracking() on v.ProductId equals p.Id
                          where ids.Contains(v.Id) && p.Status == ProductStatus.Active
                          select new { v, p.Title, p.Handle, p.ImageUrl, p.WeightGrams })
            .ToListAsync(ct);
        return rows.Select(r => new SellableVariant(r.v.Id, r.v.ProductId, r.Title, r.Handle, r.v.Title, r.ImageUrl,
            r.v.PriceCents, r.v.Sku, r.v.TrackInventory, r.v.InventoryQuantity, r.WeightGrams)).ToList();
    }

    public async Task<IReadOnlyList<SitemapEntry>> SitemapAsync(CancellationToken ct = default)
    {
        var products = await db.Products.AsNoTracking().Where(p => p.Status == ProductStatus.Active)
            .OrderBy(p => p.Handle).Take(50_000).Select(p => new { p.Handle, p.UpdatedAt }).ToListAsync(ct);
        var collections = await db.Collections.AsNoTracking().Where(c => c.Published)
            .OrderBy(c => c.Handle).Take(5_000).Select(c => new { c.Handle, c.UpdatedAt }).ToListAsync(ct);
        return products.Select(p => new SitemapEntry($"/products/{p.Handle}", p.UpdatedAt))
            .Concat(collections.Select(c => new SitemapEntry($"/collections/{c.Handle}", c.UpdatedAt)))
            .ToList();
    }

    // ---------------- helpers ----------------

    internal static IQueryable<ProductSummaryDto> Summaries(IQueryable<Product> products) =>
        products.Select(p => new ProductSummaryDto(
            p.Id, p.Title, p.Handle, p.Status, p.PriceCents, p.CompareAtPriceCents, p.ImageUrl,
            p.Variants.Count(),
            p.Variants.Any(v => v.TrackInventory) ? p.Variants.Where(v => v.TrackInventory).Sum(v => v.InventoryQuantity) : null,
            p.Variants.Any(v => !v.TrackInventory || v.InventoryQuantity > 0),
            p.UpdatedAt));

    private sealed record NormalizedInput(List<ProductImage> Images, List<ProductOption> Options, List<VariantInput> Variants);

    private (NormalizedInput Input, List<string> Errors) Normalize(CreateProductRequest r)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(r.Title)) errors.Add("A product needs a title.");
        else if (r.Title.Trim().Length > 200) errors.Add("Keep the title under 200 characters.");
        if (r.Description?.Length > 10_000) errors.Add("Keep the description under 10,000 characters.");
        if (r.SeoTitle?.Trim().Length > 70) errors.Add("Keep the search engine title under 70 characters.");
        if (r.SeoDescription?.Trim().Length > 320) errors.Add("Keep the search engine description under 320 characters.");
        if (r.Status is { } st && !Enum.IsDefined(st)) errors.Add("Unknown product status.");
        if (r.WeightGrams is <= 0 or > MaxWeightGrams) errors.Add("Weight must be more than 0 kg and at most 1,000 kg.");

        // Images: the full list, or the single image of the simple form.
        var images = (r.Images ?? (string.IsNullOrWhiteSpace(r.ImageUrl) ? [] : [new ProductImageDto(r.ImageUrl, null)]))
            .Select(i => new ProductImage { Url = i.Url.Trim(), Alt = Clean(i.Alt) })
            .ToList();
        if (images.Count > MaxImages) errors.Add($"A product can have at most {MaxImages} photos.");
        if (images.Any(i => !options.Value.IsAllowedImage(i.Url))) errors.Add("Upload product photos instead of linking to them.");
        if (images.Any(i => i.Alt?.Length > 200)) errors.Add("Keep photo descriptions under 200 characters.");

        // Options: Size, Colour, ...
        var productOptions = (r.Options ?? [])
            .Select(o => new ProductOption
            {
                Name = (o.Name ?? "").Trim(),
                Values = (o.Values ?? []).Select(v => (v ?? "").Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            })
            .ToList();
        if (productOptions.Count > 3) errors.Add("A product can have at most 3 options (e.g. size, colour, material).");
        if (productOptions.Any(o => o.Name.Length is 0 or > 40)) errors.Add("Each option needs a name under 40 characters.");
        if (productOptions.Select(o => o.Name.ToLowerInvariant()).Distinct().Count() != productOptions.Count) errors.Add("Option names must be different.");
        if (productOptions.Any(o => o.Values.Count is 0 or > 50)) errors.Add("Each option needs between 1 and 50 values.");
        if (productOptions.Any(o => o.Values.Any(v => v.Length > 60))) errors.Add("Keep option values under 60 characters.");
        if (errors.Count > 0) return (new([], [], []), errors);

        // Variants: given, generated from the options, or the single variant of the simple form.
        var variants = r.Variants
            ?? (productOptions.Count == 0
                ? [new VariantInput(null, null, null, null, r.PriceCents, r.CompareAtPriceCents, Clean(r.Sku), r.TrackInventory, r.InventoryQuantity)]
                : Combinations(productOptions).Select(c => new VariantInput(null, c.ElementAtOrDefault(0), c.ElementAtOrDefault(1), c.ElementAtOrDefault(2),
                    r.PriceCents, r.CompareAtPriceCents, null, r.TrackInventory, r.InventoryQuantity)).ToList());

        if (variants.Count == 0) errors.Add("A product needs at least one variant.");
        if (variants.Count > MaxVariants) errors.Add($"A product can have at most {MaxVariants} variants.");
        if (productOptions.Count == 0 && variants.Count > 1) errors.Add("Add an option (like Size) to sell more than one variant.");

        var normalized = new List<VariantInput>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in variants)
        {
            string?[] values = [Clean(v.Option1), Clean(v.Option2), Clean(v.Option3)];
            for (var i = 0; i < 3; i++)
            {
                if (i < productOptions.Count)
                {
                    var match = productOptions[i].Values.FirstOrDefault(x => string.Equals(x, values[i], StringComparison.OrdinalIgnoreCase));
                    if (match is null) { errors.Add($"Each variant needs a {productOptions[i].Name} from the option's values."); break; }
                    values[i] = match;
                }
                else values[i] = null;
            }
            if (!seen.Add(string.Join('\u001f', values))) errors.Add($"Two variants are both '{string.Join(" / ", values.Where(x => x is not null))}'.");
            if (v.PriceCents is < 0 or > MaxPriceCents) errors.Add("Prices must be between R0 and R1,000,000.");
            if (v.CompareAtPriceCents is { } compare && (compare <= v.PriceCents || compare > MaxPriceCents))
                errors.Add("The 'compare at' price must be higher than the price (it shows as the old price).");
            if (Clean(v.Sku)?.Length > 64) errors.Add("Keep SKUs under 64 characters.");
            if (v.InventoryQuantity is < 0 or > 1_000_000) errors.Add("Stock must be between 0 and 1,000,000.");
            normalized.Add(v with { Option1 = values[0], Option2 = values[1], Option3 = values[2], Sku = Clean(v.Sku) });
        }

        return (new(images, productOptions, normalized), errors.Distinct().ToList());
    }

    private static IEnumerable<string[]> Combinations(List<ProductOption> options)
    {
        IEnumerable<string[]> result = [[]];
        foreach (var option in options)
            result = result.SelectMany(prefix => option.Values.Select(value => prefix.Append(value).ToArray()));
        return result.Take(MaxVariants + 1);
    }

    private void SyncVariants(Product product, List<VariantInput> inputs)
    {
        var keep = inputs.Where(i => i.Id is not null).Select(i => i.Id!.Value).ToHashSet();
        foreach (var gone in product.Variants.Where(v => !keep.Contains(v.Id)).ToList())
        {
            product.Variants.Remove(gone);
            db.Variants.Remove(gone);
        }

        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            var variant = input.Id is { } id ? product.Variants.First(v => v.Id == id) : null;
            if (variant is null)
            {
                variant = new ProductVariant(product.Id);
                product.Variants.Add(variant);
                db.Variants.Add(variant); // explicit: a client-made Guid key would otherwise look like an existing row
            }
            variant.Update(input.Option1, input.Option2, input.Option3, input.PriceCents, input.CompareAtPriceCents,
                input.Sku, input.TrackInventory, input.InventoryQuantity, i);
        }
        product.RefreshSummary();
    }

    private async Task<string?> SyncCollectionsAsync(Guid productId, List<Guid> collectionIds, CancellationToken ct)
    {
        var wanted = collectionIds.Distinct().ToList();
        var existing = await db.Collections.Where(c => wanted.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
        if (existing.Count != wanted.Count) return "One of the collections doesn't exist.";

        var links = await db.CollectionProducts.Where(cp => cp.ProductId == productId).ToListAsync(ct);
        db.CollectionProducts.RemoveRange(links.Where(l => !wanted.Contains(l.CollectionId)));
        foreach (var collectionId in wanted.Where(id => links.All(l => l.CollectionId != id)))
        {
            var last = await db.CollectionProducts.Where(cp => cp.CollectionId == collectionId).MaxAsync(cp => (int?)cp.Position, ct) ?? -1;
            db.CollectionProducts.Add(new CollectionProduct(collectionId, productId, last + 1));
        }
        return null;
    }

    internal static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static ProductDto ToDto(Product p, IReadOnlyList<Guid> collectionIds) => new(
        p.Id, p.Title, p.Handle, p.Description, p.Status, p.PriceCents, p.CompareAtPriceCents, p.ImageUrl, p.SeoTitle, p.SeoDescription,
        p.Images.Select(i => new ProductImageDto(i.Url, i.Alt)).ToList(),
        p.Options.Select(o => new ProductOptionDto(o.Name, o.Values.ToList())).ToList(),
        p.Variants.OrderBy(v => v.Position).Select(v => new VariantDto(v.Id, v.Title, v.Option1, v.Option2, v.Option3,
            v.PriceCents, v.CompareAtPriceCents, v.Sku, v.TrackInventory, v.InventoryQuantity, v.Available)).ToList(),
        collectionIds, p.UpdatedAt, p.WeightGrams);
}
