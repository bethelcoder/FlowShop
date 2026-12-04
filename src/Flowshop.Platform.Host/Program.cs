using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Storage;
using Flowshop.BuildingBlocks.Storefront;
using Flowshop.Modules.Catalog;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Identity;
using Flowshop.Modules.Identity.Authorization;
using Flowshop.Modules.Identity.Persistence;
using Flowshop.Modules.Notifications;
using Flowshop.Modules.Orders;
using Flowshop.Modules.Payments;
using Flowshop.Modules.Shipping;
using Flowshop.Modules.Tenancy;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Tenancy.Persistence;
using Flowshop.Modules.Themes;
using Flowshop.Platform.Host;
using Flowshop.ServiceDefaults;
using Microsoft.AspNetCore.OutputCaching;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("flowshop-platform");

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// ---- Modules
builder.Services.AddTenancyModule(builder.Configuration);
builder.Services.AddCatalogModule(builder.Configuration);
builder.Services.AddIdentityModule(builder.Configuration);
builder.Services.AddThemesModule(builder.Configuration);
builder.Services.AddPaymentsModule(builder.Configuration);
builder.Services.AddShippingModule(builder.Configuration);
builder.Services.AddNotificationsModule(builder.Configuration);
builder.Services.AddOrdersModule(builder.Configuration);

builder.Services.PostConfigure<ThemeOptions>(o =>
    o.ThemesRoot = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, o.ThemesRoot)));
builder.Services.Configure<StorefrontOptions>(builder.Configuration.GetSection("Storefront"));
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection("Storage"));
builder.Services.AddSingleton<IBlobStorage, S3BlobStorage>();
builder.Services.Configure<CatalogOptions>(o => o.ImageUrlPrefix = builder.Configuration["Storage:PublicBaseUrl"]);

// ---- Background work. This host is the "worker": it runs the outbox processors and owns every
// handler. Run as many instances as you like; each message is still handled once (row locks).
builder.Services.AddMessageHandler<StoreWentLive, StoreWentLiveHandler>();
builder.Services.AddOutboxProcessor<FlowshopIdentityDbContext>();
builder.Services.AddOutboxProcessor<TenancyDbContext>();
builder.Services.AddOrderWorkflow();
builder.Services.AddCatalogImport(builder.Configuration, builder.Environment);
builder.Services.AddDomainChecks();

// ---- Abuse protection: per client IP. Sign-in endpoints are much stricter.
// (Per instance; move to a Redis-backed limiter if you run many instances and need exact global limits.)
var rateLimits = builder.Configuration.GetValue("RateLimits:Enabled", true);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
    {
        if (!rateLimits) return RateLimitPartition.GetNoLimiter("off");
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var auth = http.Request.Path.StartsWithSegments("/api/auth") && HttpMethods.IsPost(http.Request.Method)
                   && !http.Request.Path.StartsWithSegments("/api/auth/manage");
        return auth
            ? RateLimitPartition.GetFixedWindowLimiter("auth:" + ip, _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) })
            : RateLimitPartition.GetFixedWindowLimiter("api:" + ip, _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) });
    });
    // Test quotes call the courier's API: keep them few.
    o.AddPolicy(ShippingModule.QuoteRateLimit, http => !rateLimits ? RateLimitPartition.GetNoLimiter("off")
        : RateLimitPartition.GetFixedWindowLimiter("quote:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
});

// The dashboard (Next.js) calls this API with the auth cookie, so CORS must allow credentials
// from exactly that origin (never "*").
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration["PlatformWebOrigin"] ?? "http://localhost:3000")
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));

var app = builder.Build();

if (DatabaseMigrator.IsMigrateCommand(args))
{
    await DatabaseMigrator.MigrateAsync(app.Services, app.Configuration);
    app.Logger.LogInformation("Migrations applied.");
    return;
}

app.UseServiceDefaults();
if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseStoreAccess();   // X-Flowshop-Store header → membership check → tenant + role claim
app.UseAuthorization();

app.MapDefaultEndpoints();
app.MapIdentityModuleEndpoints();
app.MapTenancyEndpoints();
app.MapOnboardingEndpoints();
app.MapSetupEndpoints();
app.MapPaymentsEndpoints(StorePolicies.Member, StorePolicies.Admin);
app.MapShippingEndpoints(StorePolicies.Member, StorePolicies.Admin);
app.MapOrdersEndpoints(StorePolicies.Member, StorePolicies.Admin, OrderWorkflow.ReleaseStockAsync)
    .AddEndpointFilter(async (context, next) =>
    {
        // Cancelling puts stock back: product pages may need to say "in stock" again.
        var result = await next(context);
        var http = context.HttpContext;
        if (HttpMethods.IsPost(http.Request.Method) && http.User.CurrentStoreId() is { } storeId)
            await http.RequestServices.GetRequiredService<IOutputCacheStore>().EvictByTagAsync(StorefrontPages.Tag(storeId), http.RequestAborted);
        return result;
    });
app.MapOrderWorkflowEndpoints();
app.MapCatalogImportEndpoints();
app.MapDomainEndpoints();
app.MapCatalogEndpoints()
    .RequireAuthorization(StorePolicies.Member)
    .AddEndpointFilter(async (context, next) =>
    {
        // A product changed: clear that store's cached storefront pages (on every storefront instance).
        var result = await next(context);
        var http = context.HttpContext;
        if (!HttpMethods.IsGet(http.Request.Method) && http.User.CurrentStoreId() is { } storeId)
            await http.RequestServices.GetRequiredService<IOutputCacheStore>().EvictByTagAsync(StorefrontPages.Tag(storeId), http.RequestAborted);
        return result;
    });

await DatabaseMigrator.PrepareDevelopmentAsync(app);
app.Run();

public partial class Program; // for integration tests (WebApplicationFactory)
