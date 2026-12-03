using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Tenancy;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Themes;
using Microsoft.AspNetCore.StaticFiles;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddTenancyModule(builder.Configuration);
builder.Services.AddCatalogModule(builder.Configuration);
builder.Services.AddThemesModule(builder.Configuration);
// Theme folder paths in config are relative to this project.
builder.Services.PostConfigure<ThemeOptions>(o =>
    o.ThemesRoot = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, o.ThemesRoot)));

var app = builder.Build();
var contentTypes = new FileExtensionContentTypeProvider();

// 1. Which store is this? Decided only by the host name the shopper typed.
app.Use(async (context, next) =>
{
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

app.MapGet("/", async (HttpContext http, ProductService products, LiquidThemeRenderer renderer) =>
{
    var store = Store(http);
    var list = await products.ListPublishedAsync(48, http.RequestAborted);
    return await Render(http, renderer, new StorefrontPage("index", Shop(http, store), store.Name, Products: list.Select(ToDrop).ToList()));
});

app.MapGet("/products/{handle}", async (string handle, HttpContext http, ProductService products, LiquidThemeRenderer renderer) =>
{
    var store = Store(http);
    var product = await products.FindByHandleAsync(handle, http.RequestAborted);
    if (product is null) return await NotFound(http, renderer, store);
    var drop = ToDrop(product);
    return await Render(http, renderer, new StorefrontPage("product", Shop(http, store), $"{product.Title} – {store.Name}", Product: drop));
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

app.MapFallback(async (HttpContext http, LiquidThemeRenderer renderer) => await NotFound(http, renderer, Store(http)));

app.Run();

static StoreInfo Store(HttpContext http) => (StoreInfo)http.Items[typeof(StoreInfo)]!;

static ShopDrop Shop(HttpContext http, StoreInfo store) =>
    new(store.Name, $"{http.Request.Scheme}://{http.Request.Host}", store.Currency);

static ProductDrop ToDrop(ProductDto p) =>
    new(p.Title, p.Handle, $"/products/{p.Handle}", p.Description, p.PriceCents, p.CompareAtPriceCents, p.ImageUrl);

static async Task<IResult> Render(HttpContext http, LiquidThemeRenderer renderer, StorefrontPage page, int status = 200)
{
    try
    {
        var html = await renderer.RenderAsync(Store(http).ThemeName, page);
        return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
    }
    catch (Exception ex) when (ex is ThemeRenderException or InvalidOperationException)
    {
        // A broken theme must not take the whole store down silently: log it, show a plain error.
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Storefront")
            .LogError(ex, "Theme render failed for store {Store}", Store(http).Subdomain);
        return Results.Content("<!doctype html><title>Something went wrong</title><h1>This page couldn't be shown.</h1>",
            "text/html; charset=utf-8", statusCode: 500);
    }
}

static Task<IResult> NotFound(HttpContext http, LiquidThemeRenderer renderer, StoreInfo store) =>
    Render(http, renderer, new StorefrontPage("404", Shop(http, store), $"Not found – {store.Name}"), 404);
