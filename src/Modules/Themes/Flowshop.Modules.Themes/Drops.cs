namespace Flowshop.Modules.Themes;

// "Drops" are the only objects Liquid templates can see. They are deliberately separate
// from database entities so a theme can never reach internal fields or other stores' data.

public sealed record ShopDrop(string Name, string Url, string Currency);

public sealed record ProductDrop(
    string Title,
    string Handle,
    string Url,
    string? Description,
    long Price,
    long? CompareAtPrice,
    string? FeaturedImage)
{
    public bool OnSale => CompareAtPrice is { } compare && compare > Price;
}

/// <summary>Everything a storefront page render needs.</summary>
public sealed record StorefrontPage(
    string Template,
    ShopDrop Shop,
    string PageTitle,
    IReadOnlyList<ProductDrop>? Products = null,
    ProductDrop? Product = null,
    IReadOnlyDictionary<string, object>? Settings = null);
