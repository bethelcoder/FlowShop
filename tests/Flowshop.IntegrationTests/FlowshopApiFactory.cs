using Flowshop.Modules.Catalog.Persistence;
using Flowshop.Modules.Identity.Persistence;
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
/// (sign-in, memberships, roles, store header). Postgres row-level security still needs a
/// Testcontainers test against a real database.
/// </summary>
public sealed class FlowshopApiFactory : WebApplicationFactory<Program>
{
    private readonly string _database = $"flowshop-tests-{Guid.NewGuid()}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services =>
        {
            UseInMemory<TenancyDbContext>(services);
            UseInMemory<CatalogDbContext>(services);
            UseInMemory<FlowshopIdentityDbContext>(services);
        });
    }

    private void UseInMemory<TContext>(IServiceCollection services) where TContext : DbContext
    {
        services.RemoveAll<DbContextOptions<TContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<TContext>>();
        services.AddDbContext<TContext>(o => o.UseInMemoryDatabase(_database));
    }
}
