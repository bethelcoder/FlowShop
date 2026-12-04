using System.Net;
using System.Text;
using System.Text.Json;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Themes;

namespace Flowshop.Storefront.Host;

/// <summary>What search engines and link previews (WhatsApp, Facebook) see. Built by the host, never by themes.</summary>
public sealed record Seo(
    string? Description = null,
    string? CanonicalPath = null,
    string? ImageUrl = null,
    string Type = "website",
    object? JsonLd = null,
    bool NoIndex = false);

/// <summary>Shared helpers for storefront pages: the current store, theme rendering, SEO tags.</summary>
public static class StorefrontKit
{
    public const string CartCookie = "flowshop_cart";

    public static StoreInfo Store(HttpContext http) => (StoreInfo)http.Items[typeof(StoreInfo)]!;

    public static string BaseUrl(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}";

    public static ShopDrop Shop(HttpContext http) => new(Store(http).Name, BaseUrl(http), Store(http).Currency);

    public static ProductDrop ToDrop(ProductSummaryDto p) =>
        new(p.Title, p.Handle, $"/products/{p.Handle}", null, p.PriceCents, p.CompareAtPriceCents, p.ImageUrl, p.Available);

    public static ProductDrop ToDrop(ProductDto p, Guid? selectedVariant = null)
    {
        var variants = p.Variants.Select(v => new VariantDrop(v.Id.ToString("N"), v.Title.Length == 0 ? "Default" : v.Title,
            v.Option1, v.Option2, v.Option3, v.PriceCents, v.CompareAtPriceCents, v.Available, v.Sku)).ToList();
        var selected = selectedVariant is { } id ? variants.FirstOrDefault(v => v.Id == id.ToString("N")) : null;
        var shown = selected ?? variants.FirstOrDefault(v => v.Available) ?? variants.FirstOrDefault();
        return new ProductDrop(p.Title, p.Handle, $"/products/{p.Handle}", p.Description,
            shown?.Price ?? p.PriceCents, shown?.CompareAtPrice ?? p.CompareAtPriceCents, p.ImageUrl, p.Available,
            p.Images.Select(i => new ImageDrop(i.Url, i.Alt ?? p.Title)).ToList(),
            p.Options.Select((o, i) => new OptionDrop(o.Name, i + 1, o.Values)).ToList(),
            variants, selected);
    }

    public static CollectionDrop ToDrop(CollectionDto c, int productsCount) =>
        new(c.Title, c.Handle, $"/collections/{c.Handle}", c.Description, c.ImageUrl, productsCount);

    /// <summary>Published collections for the theme's navigation (loaded once per request).</summary>
    public static async Task<IReadOnlyList<CollectionDrop>> NavigationAsync(HttpContext http)
    {
        if (http.Items["nav"] is IReadOnlyList<CollectionDrop> cached) return cached;
        var collections = await http.RequestServices.GetRequiredService<CollectionService>().ListPublishedAsync(http.RequestAborted);
        var drops = collections.Select(c => ToDrop(c, c.ProductIds.Count)).ToList();
        http.Items["nav"] = drops;
        return drops;
    }

    public static async Task<IResult> RenderAsync(HttpContext http, StorefrontPage page, Seo? seo = null, int status = 200)
    {
        var store = Store(http);
        var renderer = http.RequestServices.GetRequiredService<LiquidThemeRenderer>();
        var themes = http.RequestServices.GetRequiredService<ThemeCatalog>();
        try
        {
            var html = await renderer.RenderAsync(store.ThemeName, page with
            {
                Settings = themes.ToLiquid(store.ThemeName, store.ThemeSettings),
                Collections = page.Collections ?? await NavigationAsync(http),
            });
            html = InsertBefore(html, "</head>", HeadTags(http, page, seo ?? new Seo()));
            var tail = """<script src="/__flowshop/cart.js" defer></script>""";
            if (http.Items.ContainsKey("preview")) tail += Program.PreviewBar;
            html = InsertBefore(html, "</body>", tail);
            return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
        }
        catch (Exception ex) when (ex is ThemeRenderException or InvalidOperationException)
        {
            // A broken theme must not take the whole store down silently: log it, show a plain error.
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Storefront")
                .LogError(ex, "Theme render failed for store {Store}", store.Subdomain);
            return Results.Content(SimplePage("Something went wrong", "This page couldn't be shown."), "text/html; charset=utf-8", statusCode: 500);
        }
    }

    public static Task<IResult> NotFoundAsync(HttpContext http) =>
        RenderAsync(http, new StorefrontPage("404", Shop(http), $"Not found – {Store(http).Name}"), new Seo(NoIndex: true), 404);

    /// <summary>Meta description, canonical URL, Open Graph (WhatsApp/Facebook previews) and JSON-LD for Google.</summary>
    public static string HeadTags(HttpContext http, StorefrontPage page, Seo seo)
    {
        static string A(string value) => WebUtility.HtmlEncode(value);
        var sb = new StringBuilder();
        var description = Shorten(seo.Description ?? $"Shop {Store(http).Name} online. Prices in rand, VAT included.", 300);
        sb.Append($"""<meta name="description" content="{A(description)}">""");
        if (seo.NoIndex || http.Items.ContainsKey("preview")) sb.Append("""<meta name="robots" content="noindex">""");
        if (seo.CanonicalPath is { } path) sb.Append($"""<link rel="canonical" href="{A(BaseUrl(http) + path)}">""");
        sb.Append($"""<meta property="og:site_name" content="{A(Store(http).Name)}">""");
        sb.Append($"""<meta property="og:title" content="{A(page.PageTitle)}">""");
        sb.Append($"""<meta property="og:description" content="{A(description)}">""");
        sb.Append($"""<meta property="og:type" content="{A(seo.Type)}">""");
        if (seo.CanonicalPath is { } p2) sb.Append($"""<meta property="og:url" content="{A(BaseUrl(http) + p2)}">""");
        if (seo.ImageUrl is { } image) sb.Append($"""<meta property="og:image" content="{A(image)}"><meta name="twitter:card" content="summary_large_image">""");
        if (seo.JsonLd is not null)
        {
            // "<" is escaped so no text in the data can close the script tag.
            var json = JsonSerializer.Serialize(seo.JsonLd).Replace("<", "\\u003c");
            sb.Append($"""<script type="application/ld+json">{json}</script>""");
        }
        return sb.ToString();
    }

    public static object ProductJsonLd(HttpContext http, ProductDto p) => new Dictionary<string, object?>
    {
        ["@context"] = "https://schema.org",
        ["@type"] = "Product",
        ["name"] = p.Title,
        ["description"] = p.SeoDescription ?? p.Description,
        ["image"] = p.Images.Select(i => i.Url).ToArray(),
        ["sku"] = p.Variants.FirstOrDefault()?.Sku,
        ["brand"] = new Dictionary<string, object> { ["@type"] = "Brand", ["name"] = Store(http).Name },
        ["offers"] = p.Variants.Select(v => new Dictionary<string, object?>
        {
            ["@type"] = "Offer",
            ["price"] = (v.PriceCents / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            ["priceCurrency"] = "ZAR",
            ["availability"] = v.Available ? "https://schema.org/InStock" : "https://schema.org/OutOfStock",
            ["url"] = $"{BaseUrl(http)}/products/{p.Handle}?variant={v.Id:N}",
            ["sku"] = v.Sku,
        }).ToArray(),
    };

    public static string Shorten(string text, int max)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= max ? flat : flat[..(max - 1)].TrimEnd() + "…";
    }

    public static string InsertBefore(string html, string marker, string insert)
    {
        var at = html.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? html + insert : html.Insert(at, insert);
    }

    public static string SimplePage(string title, string text) => $"""
        <!doctype html><html lang="en-ZA"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{WebUtility.HtmlEncode(title)}</title></head>
        <body style="font-family:system-ui,sans-serif;display:grid;place-items:center;min-height:90vh;margin:0;text-align:center;color:#1b1b1f">
        <main><h1 style="font-weight:600">{WebUtility.HtmlEncode(title)}</h1><p style="color:#5d5d66">{WebUtility.HtmlEncode(text)}</p></main></body></html>
        """;

    /// <summary>Page links for paginated lists, built from the path only (never echoing shopper input).</summary>
    public static PaginateDrop Paginate(string path, int page, int pageSize, int total)
    {
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        return new PaginateDrop(page, pages,
            page > 1 ? (page == 2 ? path : $"{path}?page={page - 1}") : null,
            page < pages ? $"{path}?page={page + 1}" : null,
            total);
    }
}
