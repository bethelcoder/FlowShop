namespace Flowshop.Modules.Themes;

// "Drops" are the only objects Liquid templates can see. They are deliberately separate
// from database entities so a theme can never reach internal fields or other stores' data.
// Every member a theme may read is registered in LiquidThemeRenderer.RegisterDrops.

public sealed record ShopDrop(string Name, string Url, string Currency);

public sealed record ImageDrop(string Src, string? Alt);

public sealed record OptionDrop(string Name, int Position, IReadOnlyList<string> Values);

public sealed record VariantDrop(
    string Id,
    string Title,
    string? Option1,
    string? Option2,
    string? Option3,
    long Price,
    long? CompareAtPrice,
    bool Available,
    string? Sku);

public sealed record ProductDrop(
    string Title,
    string Handle,
    string Url,
    string? Description,
    long Price,
    long? CompareAtPrice,
    string? FeaturedImage,
    bool Available = true,
    IReadOnlyList<ImageDrop>? Images = null,
    IReadOnlyList<OptionDrop>? Options = null,
    IReadOnlyList<VariantDrop>? Variants = null,
    VariantDrop? SelectedVariant = null)
{
    public bool OnSale => CompareAtPrice is { } compare && compare > Price;
    /// <summary>True when the product has no options (one variant): themes skip the variant picker.</summary>
    public bool HasOnlyDefaultVariant => (Options?.Count ?? 0) == 0;
    public bool PriceVaries => Variants is { Count: > 1 } v && v.Select(x => x.Price).Distinct().Count() > 1;
}

public sealed record CollectionDrop(
    string Title,
    string Handle,
    string Url,
    string? Description,
    string? Image,
    int ProductsCount);

/// <summary>{{ paginate.next_url }} etc. URLs are built by the host (never from shopper input).</summary>
public sealed record PaginateDrop(int CurrentPage, int Pages, string? PreviousUrl, string? NextUrl, int Items);

public sealed record SearchDrop(string Terms, bool Performed, IReadOnlyList<ProductDrop> Results);

public sealed record CartItemDrop(
    string VariantId,
    string ProductTitle,
    string VariantTitle,
    string Url,
    string? Image,
    int Quantity,
    long Price,
    long LinePrice,
    bool Available);

public sealed record CartDrop(int ItemCount, long TotalPrice, IReadOnlyList<CartItemDrop> Items, IReadOnlyList<string> Messages);

/// <summary>Everything a storefront page render needs.</summary>
public sealed record StorefrontPage(
    string Template,
    ShopDrop Shop,
    string PageTitle,
    IReadOnlyList<ProductDrop>? Products = null,
    ProductDrop? Product = null,
    IReadOnlyDictionary<string, object>? Settings = null,
    IReadOnlyList<CollectionDrop>? Collections = null,
    CollectionDrop? Collection = null,
    PaginateDrop? Paginate = null,
    SearchDrop? Search = null,
    CartDrop? Cart = null);
