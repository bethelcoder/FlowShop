using Flowshop.BuildingBlocks.DataProtection;
using Flowshop.BuildingBlocks.Storage;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Persistence;
using Flowshop.Modules.Identity.Persistence;
using Flowshop.Modules.Orders.Persistence;
using Flowshop.Modules.Payments.Persistence;
using Flowshop.Modules.Shipping.Persistence;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Tenancy.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Platform.Host;

/// <summary>
/// Applies every module's migrations as the admin database user (the app's own user can't change tables).
/// Production: run <c>dotnet Flowshop.Platform.Host.dll migrate</c> once per deploy (CI/CD job or
/// Kubernetes Job) before new app instances start. Development: also runs at startup.
/// </summary>
public static class DatabaseMigrator
{
    public static bool IsMigrateCommand(string[] args) => args.Length > 0 && args[0] == "migrate";

    public static async Task MigrateAsync(IServiceProvider services, IConfiguration configuration, CancellationToken ct = default)
    {
        var adminConnection = configuration["Migrations:AdminConnectionString"]
            ?? throw new InvalidOperationException("Migrations:AdminConnectionString is not set.");

        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        // Order matters only for readability; modules don't share tables.
        DbContext[] contexts =
        [
            sp.GetRequiredService<KeysDbContext>(),
            sp.GetRequiredService<TenancyDbContext>(),
            sp.GetRequiredService<FlowshopIdentityDbContext>(),
            sp.GetRequiredService<CatalogDbContext>(),
            sp.GetRequiredService<PaymentsDbContext>(),
            sp.GetRequiredService<ShippingDbContext>(),
            sp.GetRequiredService<OrdersDbContext>(),
        ];
        foreach (var db in contexts)
        {
            db.Database.SetConnectionString(adminConnection);
            await db.Database.MigrateAsync(ct);
        }
    }

    /// <summary>DEVELOPMENT ONLY: migrate, create the storage bucket, seed a demo store.</summary>
    public static async Task PrepareDevelopmentAsync(WebApplication app)
    {
        var section = app.Configuration.GetSection("Migrations");
        if (!app.Environment.IsDevelopment() || !section.GetValue<bool>("ApplyOnStartup")) return;

        await MigrateAsync(app.Services, app.Configuration);
        if (app.Services.GetRequiredService<IBlobStorage>() is S3BlobStorage s3) await s3.EnsureBucketAsync(app.Logger);
        if (section.GetValue<bool>("SeedDemoStore")) await SeedDemoStoreAsync(app);
    }

    private static async Task SeedDemoStoreAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var stores = scope.ServiceProvider.GetRequiredService<StoreService>();
        var (store, _) = await stores.CreateStoreAsync(new CreateStoreRequest("Demo Boutique", "demo"));
        if (store is null) return; // already seeded

        scope.ServiceProvider.GetRequiredService<TenantContext>().SetTenant(store.Id);
        var products = scope.ServiceProvider.GetRequiredService<ProductService>();
        await products.CreateAsync(new("Shweshwe Wrap Dress", 89_900, "Hand-made in Durban from 100% cotton shweshwe.", null, null));
        await products.CreateAsync(new("Rooibos Lip Balm", 6_500, "Small batch, made in the Cederberg.", null, null));
        await products.CreateAsync(new("Beaded Key Ring", 12_000, "Zulu beadwork, each one unique.", null, null));
        await stores.ChooseThemeAsync(store.Id, "boutique", new Dictionary<string, string>());
        await stores.GoLiveAsync(store.Id);

        app.Logger.LogInformation("Seeded demo store: http://demo.shops.localhost:5200");
    }
}
