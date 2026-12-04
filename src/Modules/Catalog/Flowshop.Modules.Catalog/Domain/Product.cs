using System.Text;
using Flowshop.BuildingBlocks.Persistence;

namespace Flowshop.Modules.Catalog.Domain;

public enum ProductStatus
{
    /// <summary>Only the merchant sees it.</summary>
    Draft = 0,
    /// <summary>On sale in the storefront.</summary>
    Active = 1,
    /// <summary>Hidden, kept for order history and reporting.</summary>
    Archived = 2,
}

/// <summary>A photo of a product. URLs always point at our own storage (checked on save).</summary>
public sealed class ProductImage
{
    public string Url { get; set; } = default!;
    public string? Alt { get; set; }
}

/// <summary>A way the product varies, e.g. Size: S, M, L. At most three per product.</summary>
public sealed class ProductOption
{
    public string Name { get; set; } = default!;
    public List<string> Values { get; set; } = [];
}

public sealed class Product : ITenantOwned
{
    private Product() { } // EF

    public Product(string title, long priceCents, string? description = null, string? imageUrl = null)
    {
        Id = Guid.CreateVersion7();
        Title = title.Trim();
        Handle = ToHandle(title);
        PriceCents = priceCents;
        Description = description;
        ImageUrl = imageUrl;
        if (imageUrl is not null) Images.Add(new ProductImage { Url = imageUrl });
        Status = ProductStatus.Active;
        CreatedAt = UpdatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string Title { get; private set; } = default!;
    /// <summary>URL slug, unique per store: /products/{handle}.</summary>
    public string Handle { get; private set; } = default!;
    public string? Description { get; private set; }
    public ProductStatus Status { get; private set; }

    /// <summary>Lowest variant price ("from R…"), kept here so lists don't need to load variants. Integer cents (ZAR).</summary>
    public long PriceCents { get; private set; }
    public long? CompareAtPriceCents { get; private set; }
    /// <summary>The first image, kept here for lists.</summary>
    public string? ImageUrl { get; private set; }

    public string? SeoTitle { get; private set; }
    public string? SeoDescription { get; private set; }

    /// <summary>Shipping weight of one unit, for courier quotes. Null when the merchant hasn't said.</summary>
    public int? WeightGrams { get; private set; }

    public List<ProductImage> Images { get; private set; } = [];
    public List<ProductOption> Options { get; private set; } = [];
    public List<ProductVariant> Variants { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void UseHandle(string handle) => Handle = ToHandle(handle);

    public void Update(string title, string? description, ProductStatus status, string? seoTitle, string? seoDescription,
        List<ProductImage> images, List<ProductOption> options, DateTimeOffset now)
    {
        Title = title.Trim();
        Description = description;
        Status = status;
        SeoTitle = seoTitle;
        SeoDescription = seoDescription;
        Images = images;
        Options = options;
        ImageUrl = images.FirstOrDefault()?.Url;
        UpdatedAt = now;
    }

    public void UseWeight(int? grams) => WeightGrams = grams;

    /// <summary>Adds photos after the fact (an import copying them in the background). Keeps the limit.</summary>
    public void AddImages(IEnumerable<ProductImage> images, int max, DateTimeOffset now)
    {
        Images = Images.Concat(images).DistinctBy(i => i.Url).Take(max).ToList();
        ImageUrl = Images.FirstOrDefault()?.Url;
        UpdatedAt = now;
    }

    /// <summary>Call after variants change: refreshes the "from" price shown in lists.</summary>
    public void RefreshSummary()
    {
        if (Variants.Count == 0) return;
        var cheapest = Variants.MinBy(v => v.PriceCents)!;
        PriceCents = cheapest.PriceCents;
        CompareAtPriceCents = cheapest.CompareAtPriceCents;
    }

    public static string ToHandle(string value)
    {
        var sb = new StringBuilder(value.Length);
        var lastWasDash = true;
        foreach (var ch in value.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch)) { sb.Append(ch); lastWasDash = false; }
            else if (!lastWasDash) { sb.Append('-'); lastWasDash = true; }
        }
        var handle = sb.ToString().TrimEnd('-');
        return handle.Length == 0 ? "product" : handle[..Math.Min(handle.Length, 100)].TrimEnd('-');
    }
}

/// <summary>
/// One buyable version of a product (e.g. "M / Red"), with its own price, SKU and stock.
/// A product without options has exactly one variant.
/// </summary>
public sealed class ProductVariant : ITenantOwned
{
    private ProductVariant() { } // EF

    public ProductVariant(Guid productId)
    {
        Id = Guid.CreateVersion7();
        ProductId = productId;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid ProductId { get; private set; }
    public string? Option1 { get; private set; }
    public string? Option2 { get; private set; }
    public string? Option3 { get; private set; }
    public long PriceCents { get; private set; }
    public long? CompareAtPriceCents { get; private set; }
    public string? Sku { get; private set; }
    /// <summary>When false the variant never runs out (made to order, digital, etc.).</summary>
    public bool TrackInventory { get; private set; }
    public int InventoryQuantity { get; private set; }
    public int Position { get; private set; }

    public string Title => string.Join(" / ", new[] { Option1, Option2, Option3 }.Where(o => o is not null));
    public bool Available => !TrackInventory || InventoryQuantity > 0;
    internal void AdjustStock(int delta) => InventoryQuantity += delta;

    public void Update(string? option1, string? option2, string? option3, long priceCents, long? compareAtPriceCents,
        string? sku, bool trackInventory, int inventoryQuantity, int position)
    {
        Option1 = option1;
        Option2 = option2;
        Option3 = option3;
        PriceCents = priceCents;
        CompareAtPriceCents = compareAtPriceCents;
        Sku = sku;
        TrackInventory = trackInventory;
        InventoryQuantity = inventoryQuantity;
        Position = position;
    }
}

/// <summary>A hand-picked group of products, e.g. "New in" or "Dresses".</summary>
public sealed class Collection : ITenantOwned
{
    private Collection() { } // EF

    public Collection(string title)
    {
        Id = Guid.CreateVersion7();
        Title = title.Trim();
        Handle = Product.ToHandle(title);
        CreatedAt = UpdatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string Title { get; private set; } = default!;
    public string Handle { get; private set; } = default!;
    public string? Description { get; private set; }
    public string? ImageUrl { get; private set; }
    public bool Published { get; private set; } = true;
    public string? SeoTitle { get; private set; }
    public string? SeoDescription { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public List<CollectionProduct> Products { get; private set; } = [];

    public void UseHandle(string handle) => Handle = Product.ToHandle(handle);

    public void Update(string title, string? description, string? imageUrl, bool published, string? seoTitle, string? seoDescription, DateTimeOffset now)
    {
        Title = title.Trim();
        Description = description;
        ImageUrl = imageUrl;
        Published = published;
        SeoTitle = seoTitle;
        SeoDescription = seoDescription;
        UpdatedAt = now;
    }
}

public sealed class CollectionProduct : ITenantOwned
{
    private CollectionProduct() { } // EF

    public CollectionProduct(Guid collectionId, Guid productId, int position)
    {
        CollectionId = collectionId;
        ProductId = productId;
        Position = position;
    }

    public Guid TenantId { get; set; }
    public Guid CollectionId { get; private set; }
    public Guid ProductId { get; private set; }
    public int Position { get; private set; }
}
