using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Persistence;
using Flowshop.Modules.Identity.Persistence;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Tenancy.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Platform.Host;

/// <summary>
/// DEVELOPMENT ONLY: applies each module's migrations as the admin database user, then seeds a demo store.
/// In production, run migrations from the deploy pipeline instead of at app startup.
/// </summary>
public static class DevDatabase
{
    public static async Task PrepareAsync(WebApplication app)
    {
        var section = app.Configuration.GetSection("Migrations");
        if (!app.Environment.IsDevelopment() || !section.GetValue<bool>("ApplyOnStartup")) return;

        var adminConnection = section["AdminConnectionString"]
            ?? throw new InvalidOperationException("Migrations:AdminConnectionString is not set.");

        using (var scope = app.Services.CreateScope())
        {
            await MigrateAsync(scope.ServiceProvider.GetRequiredService<TenancyDbContext>(), adminConnection);
            await MigrateAsync(scope.ServiceProvider.GetRequiredService<CatalogDbContext>(), adminConnection);
            await MigrateAsync(scope.ServiceProvider.GetRequiredService<FlowshopIdentityDbContext>(), adminConnection);
        }

        if (section.GetValue<bool>("SeedDemoStore")) await SeedDemoStoreAsync(app);
    }

    private static async Task MigrateAsync(DbContext db, string adminConnection)
    {
        db.Database.SetConnectionString(adminConnection);
        await db.Database.MigrateAsync();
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

        app.Logger.LogInformation("Seeded demo store: http://demo.shops.localhost:5200");
    }
}
