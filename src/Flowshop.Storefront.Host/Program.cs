using System.Net;
using Flowshop.BuildingBlocks.Storefront;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Tenancy;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Themes;
using Flowshop.ServiceDefaults;
using Flowshop.Storefront.Host;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.StaticFiles;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("flowshop-storefront");

builder.Services.AddTenancyModule(builder.Configuration);
builder.Services.AddCatalogModule(builder.Configuration);
builder.Services.AddThemesModule(builder.Configuration);
// Theme folder paths in config are relative to this project.
builder.Services.PostConfigure<ThemeOptions>(o =>
    o.ThemesRoot = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, o.ThemesRoot)));
builder.Services.Configure<OutputCacheOptions>(o => o.AddBasePolicy(new StorePagePolicy()));

var app = builder.Build();
var contentTypes = new FileExtensionContentTypeProvider();

app.UseServiceDefaults();
app.MapDefaultEndpoints();

// 1. Which store is this? Decided only by the host name the shopper typed.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/health")) { await next(); return; }

    var resolver = context.RequestServices.GetRequiredService<IStoreResolver>();
    var store = await resolver.ResolveByHostAsync(context.Request.Host.Value ?? string.Empty, context.RequestAborted);
    if (store is null)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsync("<!doctype html><title>Store not found</title><h1>This store doesn't exist (yet).</h1>");
        return;
    }

    context.RequestServices.GetRequiredService<TenantContext>().SetTenant(store.Id);
    context.Items[typeof(StoreInfo)] = store;
    await next();
});

// 2. A merchant's preview link: swap the one-time URL token for a cookie on this store's host, then show the store.
app.MapGet("/__preview", (string? token, HttpContext http, PreviewTokens previews) =>
{
    var store = Store(http);
    if (!previews.IsValidFor(token, store.Id)) return Results.Content(Page("Preview link expired",
        "Open the preview again from your Flowshop dashboard."), "text/html; charset=utf-8", statusCode: 403);

    http.Response.Cookies.Append(PreviewTokens.CookieName, token!, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = http.Request.IsHttps,
        MaxAge = PreviewTokens.Lifetime,
    });
    return Results.Redirect("/");
});

// 3. Stores still in onboarding are closed to shoppers; the merchant sees them through a preview cookie.
app.Use(async (context, next) =>
{
    var store = context.Items[typeof(StoreInfo)] as StoreInfo;
    if (store is null || store.IsLive || context.Request.Path.StartsWithSegments("/__preview")
        || context.Request.Path.StartsWithSegments("/health") || context.Request.Path.StartsWithSegments("/assets"))
    {
        await next();
        return;
    }

    var previews = context.RequestServices.GetRequiredService<PreviewTokens>();
    if (previews.IsValidFor(context.Request.Cookies[PreviewTokens.CookieName], store.Id))
    {
        context.Items["preview"] = true;
        context.Response.Headers["X-Robots-Tag"] = "noindex";
        await next();
        return;
    }

    context.Response.Headers["X-Robots-Tag"] = "noindex";
    context.Response.ContentType = "text/html; charset=utf-8";
    await context.Response.WriteAsync(Page($"{store.Name} is opening soon", "We're putting the finishing touches on the store. Check back soon!"));
});

// 4. Shared page cache for live stores (see StorePagePolicy).
app.UseOutputCache();

app.MapGet("/", async (HttpContext http, ProductService products, LiquidThemeRenderer renderer, ThemeCatalog themes) =>
{
    var store = Store(http);
    var list = await products.ListPublishedAsync(48, http.RequestAborted);
    return await Render(http, renderer, themes, new StorefrontPage("index", Shop(http, store), store.Name, Products: list.Select(ToDrop).ToList()));
});

app.MapGet("/products/{handle}", async (string handle, HttpContext http, ProductService products, LiquidThemeRenderer renderer, ThemeCatalog themes) =>
{
    var store = Store(http);
    var product = await products.FindByHandleAsync(handle, http.RequestAborted);
    if (product is null) return await NotFound(http, renderer, themes, store);
    return await Render(http, renderer, themes, new StorefrontPage("product", Shop(http, store), $"{product.Title} – {store.Name}", Product: ToDrop(product)));
});

// Theme assets (CSS, JS, images). Only files inside the store's theme assets folder are served.
app.MapGet("/assets/{**path}", (string path, HttpContext http, LiquidThemeRenderer renderer) =>
{
    var assetsDir = Path.Combine(renderer.ThemeDirectory(Store(http).ThemeName), "assets") + Path.DirectorySeparatorChar;
    var fullPath = Path.GetFullPath(Path.Combine(assetsDir, path));
    if (!fullPath.StartsWith(assetsDir, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
        return Results.NotFound();

    http.Response.Headers.CacheControl = "public, max-age=3600";
    return Results.File(fullPath, contentTypes.TryGetContentType(fullPath, out var type) ? type : "application/octet-stream");
});

app.MapFallback(async (HttpContext http, LiquidThemeRenderer renderer, ThemeCatalog themes) => await NotFound(http, renderer, themes, Store(http)));

app.Run();

static StoreInfo Store(HttpContext http) => (StoreInfo)http.Items[typeof(StoreInfo)]!;

static ShopDrop Shop(HttpContext http, StoreInfo store) =>
    new(store.Name, $"{http.Request.Scheme}://{http.Request.Host}", store.Currency);

static ProductDrop ToDrop(ProductDto p) =>
    new(p.Title, p.Handle, $"/products/{p.Handle}", p.Description, p.PriceCents, p.CompareAtPriceCents, p.ImageUrl);

static async Task<IResult> Render(HttpContext http, LiquidThemeRenderer renderer, ThemeCatalog themes, StorefrontPage page, int status = 200)
{
    var store = Store(http);
    try
    {
        var html = await renderer.RenderAsync(store.ThemeName, page with { Settings = themes.ToLiquid(store.ThemeName, store.ThemeSettings) });
        if (http.Items.ContainsKey("preview")) html = html.Replace("</body>", PreviewBar + "</body>", StringComparison.OrdinalIgnoreCase);
        return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
    }
    catch (Exception ex) when (ex is ThemeRenderException or InvalidOperationException)
    {
        // A broken theme must not take the whole store down silently: log it, show a plain error.
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Storefront")
            .LogError(ex, "Theme render failed for store {Store}", store.Subdomain);
        return Results.Content(Page("Something went wrong", "This page couldn't be shown."), "text/html; charset=utf-8", statusCode: 500);
    }
}

static Task<IResult> NotFound(HttpContext http, LiquidThemeRenderer renderer, ThemeCatalog themes, StoreInfo store) =>
    Render(http, renderer, themes, new StorefrontPage("404", Shop(http, store), $"Not found – {store.Name}"), 404);

static string Page(string title, string text) => $"""
    <!doctype html><html lang="en-ZA"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
    <title>{WebUtility.HtmlEncode(title)}</title></head>
    <body style="font-family:system-ui,sans-serif;display:grid;place-items:center;min-height:90vh;margin:0;text-align:center;color:#1b1b1f">
    <main><h1 style="font-weight:600">{WebUtility.HtmlEncode(title)}</h1><p style="color:#5d5d66">{WebUtility.HtmlEncode(text)}</p></main></body></html>
    """;

public partial class Program
{
    private const string PreviewBar =
        """<div style="position:fixed;bottom:0;left:0;right:0;background:#1b1b1f;color:#fff;font:14px system-ui,sans-serif;padding:10px;text-align:center;z-index:9999">Preview: only you can see this store until it goes live.</div>""";
}
