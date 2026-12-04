using Flowshop.BuildingBlocks.DataProtection;
using Flowshop.Modules.Catalog.Persistence;
using Flowshop.Modules.Identity.Persistence;
using Flowshop.Modules.Payments.Persistence;
using Flowshop.Modules.Shipping.Persistence;
using Flowshop.Modules.Tenancy.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Flowshop.IntegrationTests;

/// <summary>
/// Runs the real Platform API in memory with in-memory databases. This proves the HTTP-level rules
/// (sign-in, memberships, roles, store header, onboarding). Postgres row-level security and the outbox
/// are proven against a real database in Flowshop.DatabaseTests.
/// </summary>
public sealed class FlowshopApiFactory : WebApplicationFactory<Program>
{
    private readonly string _database = $"flowshop-tests-{Guid.NewGuid()}";
    public const string StorageBaseUrl = "http://storage.test/flowshop-media";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Outbox:Enabled", "false");       // no background polling of in-memory databases
        builder.UseSetting("RateLimits:Enabled", "false");   // tests sign in many users from one "IP"
        builder.UseSetting("Themes:ThemesRoot", "../../themes");
        builder.UseSetting("Storage:PublicBaseUrl", StorageBaseUrl);
        builder.UseSetting("Storefront:UrlTemplate", "http://{subdomain}.shops.test");
        builder.UseSetting("Payments:PayFastServerConfirmation", "false"); // no calls to PayFast from tests
        builder.ConfigureServices(services =>
        {
            UseInMemory<TenancyDbContext>(services);
            UseInMemory<CatalogDbContext>(services);
            UseInMemory<FlowshopIdentityDbContext>(services);
            UseInMemory<PaymentsDbContext>(services);
            UseInMemory<ShippingDbContext>(services);
            UseInMemory<KeysDbContext>(services);
            UseInMemory<Flowshop.Modules.Orders.Persistence.OrdersDbContext>(services);
        });
    }

    private void UseInMemory<TContext>(IServiceCollection services) where TContext : DbContext
    {
        services.RemoveAll<DbContextOptions<TContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<TContext>>();
        services.AddDbContext<TContext>(o => o.UseInMemoryDatabase(_database));
    }
}
