using System.Globalization;
using System.Net;
using System.Security;
using System.Text;
using System.Threading.RateLimiting;
using Flowshop.BuildingBlocks.Storefront;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Orders;
using Flowshop.Modules.Orders.Application;
using Flowshop.Modules.Payments;
using Flowshop.Modules.Shipping;
using Flowshop.Modules.Tenancy;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Themes;
using Flowshop.ServiceDefaults;
using Flowshop.Storefront.Host;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.StaticFiles;
using static Flowshop.Storefront.Host.StorefrontKit;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("flowshop-storefront");

builder.Services.AddTenancyModule(builder.Configuration);
builder.Services.AddCatalogModule(builder.Configuration);
builder.Services.AddThemesModule(builder.Configuration);
builder.Services.AddOrdersModule(builder.Configuration);
builder.Services.AddPaymentsModule(builder.Configuration);
builder.Services.AddShippingModule(builder.Configuration);
// Theme folder paths in config are relative to this project.
builder.Services.PostConfigure<ThemeOptions>(o =>
    o.ThemesRoot = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, o.ThemesRoot)));
builder.Services.Configure<OutputCacheOptions>(o => o.AddBasePolicy(new StorePagePolicy()));

// Shopper actions (add to cart, checkout) are limited per IP; page views are cached instead.
var rateLimits = builder.Configuration.GetValue("RateLimits:Enabled", true);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
    {
        if (!rateLimits || HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
            return RateLimitPartition.GetNoLimiter("reads");
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return http.Request.Path.StartsWithSegments("/checkout") || http.Request.Path.StartsWithSegments("/orders")
            ? RateLimitPartition.GetFixedWindowLimiter("checkout:" + ip, _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(5) })
            : RateLimitPartition.GetFixedWindowLimiter("cart:" + ip, _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) });
    });
});

var app = builder.Build();
var contentTypes = new FileExtensionContentTypeProvider();

app.UseServiceDefaults();
app.MapDefaultEndpoints();

// 0. The TLS front door (Caddy on-demand TLS, see deploy/Caddyfile) asks before getting a certificate
// for a host name: only our stores' subdomains and verified merchant domains get one.
app.MapGet("/__flowshop/tls-allowed", async (string? domain, DomainService domains, CancellationToken ct) =>
    !string.IsNullOrWhiteSpace(domain) && await domains.MayServeAsync(domain, ct) ? Results.Ok() : Results.NotFound());

// 1. Which store is this? Decided only by the host name the shopper typed.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/health") || context.Request.Path.StartsWithSegments("/__flowshop/tls-allowed"))
    {
        await next();
        return;
    }

    var resolver = context.RequestServices.GetRequiredService<IStoreResolver>();
    var store = await resolver.ResolveByHostAsync(context.Request.Host.Value ?? string.Empty, context.RequestAborted);
    if (store is null)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsync("<!doctype html><title>Store not found</title><h1>This store doesn't exist (yet).</h1>");
        return;
    }

    // The merchant's own domain is the store's address: send shoppers (and search engines) there. 302, not
    // 301: browsers remember a 301 for ever, which would strand shoppers if the merchant later removes the domain.
    if (store.PrimaryDomain is { } primary && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
        && HostParser.Normalize(context.Request.Host.Value ?? "") != primary
        && !context.Request.Path.StartsWithSegments("/__flowshop"))
    {
        var template = app.Configuration["Storefront:CustomDomainUrlTemplate"] ?? "https://{domain}";
        context.Response.Redirect(template.Replace("{domain}", primary, StringComparison.Ordinal)
            + context.Request.PathBase + context.Request.Path + context.Request.QueryString);
        return;
    }

    context.RequestServices.GetRequiredService<TenantContext>().SetTenant(store.Id);
    context.Items[typeof(StoreInfo)] = store;
    await next();
});

// 2. Form posts must come from this store's own pages (cross-site request forgery). Browsers always send
// Origin on POST; a missing Origin falls back to Referer.
app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method) && context.Items.ContainsKey(typeof(StoreInfo)))
    {
        var expected = BaseUrl(context);
        var origin = context.Request.Headers.Origin.ToString();
        var referer = context.Request.Headers.Referer.ToString();
        var ok = origin.Length > 0
            ? string.Equals(origin, expected, StringComparison.OrdinalIgnoreCase)
            : referer.Length == 0 || referer.StartsWith(expected + "/", StringComparison.OrdinalIgnoreCase);
        if (!ok)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync("Forbidden");
            return;
        }
    }
    await next();
});

app.UseRateLimiter();

// 3. A merchant's preview link: swap the one-time URL token for a cookie on this store's host, then show the store.
app.MapGet("/__preview", (string? token, HttpContext http, PreviewTokens previews) =>
{
    var store = Store(http);
    if (!previews.IsValidFor(token, store.Id)) return Results.Content(SimplePage("Preview link expired",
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

// 4. Stores still in onboarding are closed to shoppers; the merchant sees them through a preview cookie.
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
    await context.Response.WriteAsync(SimplePage($"{store.Name} is opening soon", "We're putting the finishing touches on the store. Check back soon!"));
});

// 5. Shared page cache for live stores (see StorePagePolicy: cart, checkout and orders are never cached).
app.UseOutputCache();

const int PageSize = 24;

app.MapGet("/", async (HttpContext http, ProductService products) =>
{
    var store = Store(http);
    var list = await products.ListPublishedAsync(48, 0, http.RequestAborted);
    return await RenderAsync(http, new StorefrontPage("index", Shop(http), store.Name, Products: list.Select(ToDrop).ToList()),
        new Seo(CanonicalPath: "/", ImageUrl: list.FirstOrDefault(p => p.ImageUrl is not null)?.ImageUrl, JsonLd: new Dictionary<string, object>
        {
            ["@context"] = "https://schema.org", ["@type"] = "WebSite", ["name"] = store.Name, ["url"] = BaseUrl(http) + "/",
            ["potentialAction"] = new Dictionary<string, object>
            {
                ["@type"] = "SearchAction", ["target"] = BaseUrl(http) + "/search?q={search_term_string}", ["query-input"] = "required name=search_term_string",
            },
        }));
});

app.MapGet("/collections", async (HttpContext http) =>
{
    var collections = await NavigationAsync(http);
    return await RenderAsync(http, new StorefrontPage("list-collections", Shop(http), $"Collections – {Store(http).Name}", Collections: collections),
        new Seo(CanonicalPath: "/collections"));
});

app.MapGet("/collections/all", async (HttpContext http, ProductService products, int? page) =>
{
    var current = Math.Max(1, page ?? 1);
    var total = await products.CountPublishedAsync(http.RequestAborted);
    var list = await products.ListPublishedAsync(PageSize, (current - 1) * PageSize, http.RequestAborted);
    if (current > 1 && list.Count == 0) return await NotFoundAsync(http);
    var collection = new CollectionDrop("All products", "all", "/collections/all", null, null, total);
    return await RenderAsync(http, new StorefrontPage("collection", Shop(http), $"All products – {Store(http).Name}",
            Products: list.Select(ToDrop).ToList(), Collection: collection, Paginate: Paginate("/collections/all", current, PageSize, total)),
        new Seo(CanonicalPath: current == 1 ? "/collections/all" : $"/collections/all?page={current}"));
});

app.MapGet("/collections/{handle}", async (string handle, HttpContext http, CollectionService collections, int? page) =>
{
    var current = Math.Max(1, page ?? 1);
    var found = await collections.FindPublishedAsync(handle, PageSize, (current - 1) * PageSize, http.RequestAborted);
    if (found is not { } f || (current > 1 && f.Products.Count == 0)) return await NotFoundAsync(http);
    var path = $"/collections/{f.Collection.Handle}";
    return await RenderAsync(http, new StorefrontPage("collection", Shop(http), $"{f.Collection.SeoTitle ?? f.Collection.Title} – {Store(http).Name}",
            Products: f.Products.Select(ToDrop).ToList(), Collection: ToDrop(f.Collection, f.Total), Paginate: Paginate(path, current, PageSize, f.Total)),
        new Seo(f.Collection.SeoDescription ?? f.Collection.Description, current == 1 ? path : $"{path}?page={current}", f.Collection.ImageUrl));
});

app.MapGet("/products/{handle}", async (string handle, HttpContext http, ProductService products, string? variant) =>
{
    var product = await products.FindByHandleAsync(handle, http.RequestAborted);
    if (product is null) return await NotFoundAsync(http);
    Guid? selected = Guid.TryParse(variant, out var id) ? id : null;
    return await RenderAsync(http, new StorefrontPage("product", Shop(http), $"{product.SeoTitle ?? product.Title} – {Store(http).Name}",
            Product: ToDrop(product, selected)),
        new Seo(product.SeoDescription ?? product.Description, $"/products/{product.Handle}", product.ImageUrl, "product", ProductJsonLd(http, product)));
});

app.MapGet("/search", async (HttpContext http, ProductService products, string? q) =>
{
    var terms = (q ?? "").Trim();
    if (terms.Length > 100) terms = terms[..100];
    var results = terms.Length == 0 ? [] : await products.SearchAsync(terms, 48, http.RequestAborted);
    return await RenderAsync(http, new StorefrontPage("search", Shop(http), terms.Length == 0 ? $"Search – {Store(http).Name}" : $"Search: {terms} – {Store(http).Name}",
            Search: new SearchDrop(terms, terms.Length > 0, results.Select(ToDrop).ToList())),
        new Seo(NoIndex: true));
});

// ---- Cart. The cookie holds a random token; the server keeps only its hash.

app.MapGet("/cart", async (HttpContext http) =>
{
    var cart = await Checkout.PriceAsync(http);
    http.Response.Headers.CacheControl = "no-store";
    return await RenderAsync(http, new StorefrontPage("cart", Shop(http), $"Your cart – {Store(http).Name}", Cart: cart.Drop), new Seo(NoIndex: true));
});

app.MapGet("/cart.json", async (HttpContext http) =>
{
    var cart = await Checkout.PriceAsync(http);
    http.Response.Headers.CacheControl = "no-store";
    return Results.Json(new { item_count = cart.Drop.ItemCount, total_price = cart.Drop.TotalPrice });
});

app.MapPost("/cart/add", async (HttpContext http, CartService carts, ProductService products) =>
{
    var form = await http.Request.ReadFormAsync(http.RequestAborted);
    if (!Guid.TryParse(form["id"], out var variantId)) return Results.Redirect("/cart");
    var quantity = int.TryParse(form["quantity"], NumberStyles.None, CultureInfo.InvariantCulture, out var q) ? q : 1;

    var sellable = (await products.GetSellableAsync([variantId], http.RequestAborted)).FirstOrDefault();
    if (sellable is null || !sellable.Available) return Results.Redirect(sellable is null ? "/cart" : $"/products/{sellable.ProductHandle}?variant={variantId:N}");

    var (token, _, _) = await carts.AddAsync(Checkout.CartToken(http), variantId, quantity, http.RequestAborted);
    Checkout.SetCartCookie(http, token);
    return Results.Redirect("/cart");
});

// Quantity changes: fields "id" + "quantity" (0 removes), or "updates[<variantId>]" for every line at once.
app.MapPost("/cart/change", async (HttpContext http, CartService carts) =>
{
    var form = await http.Request.ReadFormAsync(http.RequestAborted);
    var token = Checkout.CartToken(http);
    var changes = new List<(Guid, int)>();
    if (Guid.TryParse(form["id"], out var single) && int.TryParse(form["quantity"], NumberStyles.None, CultureInfo.InvariantCulture, out var qty))
        changes.Add((single, qty));
    foreach (var key in form.Keys.Where(k => k.StartsWith("updates[", StringComparison.Ordinal) && k.EndsWith(']')).Take(CartService.MaxLines))
        if (Guid.TryParse(key[8..^1], out var id) && int.TryParse(form[key], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            changes.Add((id, n));

    if (Guid.TryParse(form["remove"], out var gone)) changes.Add((gone, 0)); // applied last: wins over that line's quantity box
    foreach (var (id, n) in changes) await carts.SetQuantityAsync(token, id, n, http.RequestAborted);
    return Results.Redirect(form.ContainsKey("checkout") ? "/checkout" : "/cart");
});

// Keeps the cart count in theme headers right even though pages come from the shared cache.
app.MapGet("/__flowshop/cart.js", (HttpContext http) =>
{
    http.Response.Headers.CacheControl = "public, max-age=3600";
    return Results.Text("""
        (()=>{if(!document.querySelector('[data-cart-count]'))return;
        fetch('/cart.json',{credentials:'same-origin'}).then(r=>r.ok?r.json():null).then(c=>{if(!c)return;
        document.querySelectorAll('[data-cart-count]').forEach(e=>{e.textContent=c.item_count;e.hidden=c.item_count===0;});}).catch(()=>{});})();
        """, "text/javascript");
});

// ---- Checkout (rendered by Flowshop, not the theme, so every store's checkout is safe and the same).

app.MapGet("/checkout", async (HttpContext http) =>
{
    var cart = await Checkout.PriceAsync(http);
    if (cart.Lines.Count == 0 && cart.Drop.Messages.Count == 0) return Results.Redirect("/cart");
    return Checkout.Page(http, cart, await Checkout.LoadOptionsAsync(http), new CheckoutForm(), []);
});

// (Typed as a route handler on purpose: a bare HttpContext lambda would bind as a RequestDelegate and drop the result.)
app.MapPost("/checkout", async Task<IResult> (HttpContext http) => await Checkout.PlaceOrderAsync(http));

// ---- Order status: the URL holds a long random token, which is the shopper's only key to the order.

app.MapGet("/orders/{token}", async (string token, HttpContext http, OrderService orders) =>
    await orders.FindByTokenAsync(token, http.RequestAborted) is { } order
        ? await Checkout.OrderPageAsync(http, order)
        : await NotFoundAsync(http));

app.MapPost("/orders/{token}/pay", async (string token, HttpContext http, OrderService orders, TimeProvider clock) =>
{
    var order = await orders.FindByTokenAsync(token, http.RequestAborted);
    if (order is null) return await NotFoundAsync(http);
    if (order.Status != Flowshop.Modules.Orders.Domain.OrderStatus.AwaitingPayment || order.PaymentDueAt <= clock.GetUtcNow())
        return Results.Redirect($"/orders/{order.AccessToken}");
    return await Checkout.StartPaymentAsync(http, order);
});

app.MapGet("/orders/{token}/invoice", async (string token, HttpContext http, OrderService orders) =>
    await orders.FindByTokenAsync(token, http.RequestAborted) is { } order
        ? Checkout.Html(http, InvoiceRenderer.Render(order))
        : await NotFoundAsync(http));

// ---- Search engines

app.MapGet("/robots.txt", (HttpContext http) =>
{
    var store = Store(http);
    var body = store.IsLive
        ? $"User-agent: *\nDisallow: /cart\nDisallow: /checkout\nDisallow: /orders/\nDisallow: /search\nDisallow: /__flowshop/\n\nSitemap: {BaseUrl(http)}/sitemap.xml\n"
        : "User-agent: *\nDisallow: /\n";
    return Results.Text(body, "text/plain");
});

app.MapGet("/sitemap.xml", async (HttpContext http, ProductService products) =>
{
    var entries = await products.SitemapAsync(http.RequestAborted);
    var sb = new StringBuilder("""<?xml version="1.0" encoding="UTF-8"?><urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">""");
    sb.Append($"<url><loc>{SecurityElement.Escape(BaseUrl(http) + "/")}</loc></url>");
    foreach (var e in entries)
        sb.Append($"<url><loc>{SecurityElement.Escape(BaseUrl(http) + e.Path)}</loc><lastmod>{e.UpdatedAt.UtcDateTime:yyyy-MM-dd}</lastmod></url>");
    sb.Append("</urlset>");
    return Results.Content(sb.ToString(), "application/xml; charset=utf-8");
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

app.MapFallback(async Task<IResult> (HttpContext http) => await NotFoundAsync(http));

app.Run();

public partial class Program
{
    internal const string PreviewBar =
        """<div style="position:fixed;bottom:0;left:0;right:0;background:#1b1b1f;color:#fff;font:14px system-ui,sans-serif;padding:10px;text-align:center;z-index:9999">Preview: only you can see this store until it goes live.</div>""";
}
