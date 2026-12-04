using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Catalog.Domain;

namespace Flowshop.Modules.Catalog.Contracts;

public sealed record ProductImageDto(string Url, string? Alt);
public sealed record ProductOptionDto(string Name, IReadOnlyList<string> Values);

public sealed record VariantDto(
    Guid Id,
    string Title,
    string? Option1,
    string? Option2,
    string? Option3,
    long PriceCents,
    long? CompareAtPriceCents,
    string? Sku,
    bool TrackInventory,
    int InventoryQuantity,
    bool Available);

/// <summary>A product with everything needed to show or edit it.</summary>
public sealed record ProductDto(
    Guid Id,
    string Title,
    string Handle,
    string? Description,
    ProductStatus Status,
    long PriceCents,
    long? CompareAtPriceCents,
    string? ImageUrl,
    string? SeoTitle,
    string? SeoDescription,
    IReadOnlyList<ProductImageDto> Images,
    IReadOnlyList<ProductOptionDto> Options,
    IReadOnlyList<VariantDto> Variants,
    IReadOnlyList<Guid> CollectionIds,
    DateTimeOffset UpdatedAt,
    int? WeightGrams = null)
{
    public bool Available => Variants.Any(v => v.Available);
}

/// <summary>A row in a product list.</summary>
public sealed record ProductSummaryDto(
    Guid Id,
    string Title,
    string Handle,
    ProductStatus Status,
    long PriceCents,
    long? CompareAtPriceCents,
    string? ImageUrl,
    int VariantCount,
    /// <summary>Units in stock across tracked variants; null when nothing is tracked.</summary>
    int? Inventory,
    bool Available,
    DateTimeOffset UpdatedAt);

public sealed record VariantInput(
    Guid? Id,
    string? Option1,
    string? Option2,
    string? Option3,
    long PriceCents,
    long? CompareAtPriceCents = null,
    string? Sku = null,
    bool TrackInventory = false,
    int InventoryQuantity = 0);

/// <summary>
/// Create or replace a product. The simple form (title + price) makes a product with one variant;
/// send <see cref="Options"/> and <see cref="Variants"/> for sizes, colours, etc.
/// </summary>
public sealed record CreateProductRequest(
    string Title,
    long PriceCents,
    string? Description,
    string? ImageUrl,
    string? Handle,
    ProductStatus? Status = null,
    string? SeoTitle = null,
    string? SeoDescription = null,
    List<ProductImageDto>? Images = null,
    List<ProductOptionDto>? Options = null,
    List<VariantInput>? Variants = null,
    long? CompareAtPriceCents = null,
    string? Sku = null,
    bool TrackInventory = false,
    int InventoryQuantity = 0,
    List<Guid>? CollectionIds = null,
    /// <summary>Shipping weight of one unit in grams (used for courier quotes).</summary>
    int? WeightGrams = null);

public sealed record CollectionDto(
    Guid Id,
    string Title,
    string Handle,
    string? Description,
    string? ImageUrl,
    bool Published,
    string? SeoTitle,
    string? SeoDescription,
    IReadOnlyList<Guid> ProductIds,
    DateTimeOffset UpdatedAt);

public sealed record SaveCollectionRequest(
    string Title,
    string? Description = null,
    string? ImageUrl = null,
    bool Published = true,
    string? Handle = null,
    string? SeoTitle = null,
    string? SeoDescription = null,
    List<Guid>? ProductIds = null);

/// <summary>What the cart and checkout need to price a line. Only for active products.</summary>
public sealed record SellableVariant(
    Guid VariantId,
    Guid ProductId,
    string ProductTitle,
    string ProductHandle,
    string VariantTitle,
    string? ImageUrl,
    long PriceCents,
    string? Sku,
    bool TrackInventory,
    int InventoryQuantity,
    int? WeightGrams = null)
{
    public bool Available => !TrackInventory || InventoryQuantity > 0;
}

public sealed record StockLine(Guid VariantId, int Quantity);

/// <summary>For sitemap.xml.</summary>
public sealed record SitemapEntry(string Path, DateTimeOffset UpdatedAt);

/// <summary>
/// Command: copy an imported product's photos from the old store into our storage, then attach them.
/// Queued in the catalog outbox with the product, so a crash or a slow old store doesn't lose them.
/// The host handles it (it owns storage and outbound HTTP).
/// </summary>
[MessageType("catalog.copy-product-images.v1")]
public sealed record CopyProductImages(Guid StoreId, Guid ProductId, IReadOnlyList<ProductImageDto> Images) : IMessage;

public enum ImportOutcome { Create, AlreadyExists, Invalid }

public sealed record ImportProductRow(int Row, string Title, string Handle, int Variants, int Photos, ProductStatus Status,
    ImportOutcome Outcome, string? Problem);

public sealed record ImportIssueDto(int Row, string Product, string Message);

/// <summary>What an import will do (preview) or did.</summary>
public sealed record ImportReport(
    string Format,
    bool Imported,
    int Created,
    int AlreadyExist,
    int Invalid,
    int PhotosQueued,
    IReadOnlyList<string> NewCollections,
    IReadOnlyList<ImportProductRow> Products,
    IReadOnlyList<ImportIssueDto> Warnings);
