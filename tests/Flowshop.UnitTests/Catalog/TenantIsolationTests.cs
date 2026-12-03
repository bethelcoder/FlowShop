using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Catalog.Application;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Domain;
using Flowshop.Modules.Catalog.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.UnitTests.Catalog;

/// <summary>
/// The EF layer of store isolation. (The Postgres row-level-security layer needs a real database:
/// add Testcontainers integration tests for it next.)
/// </summary>
public class TenantIsolationTests
{
    private readonly string _database = Guid.NewGuid().ToString();

    private (CatalogDbContext Db, ProductService Service) For(Guid? storeId)
    {
        var tenant = new TenantContext();
        if (storeId is { } id) tenant.SetTenant(id);
        var db = new CatalogDbContext(new DbContextOptionsBuilder<CatalogDbContext>().UseInMemoryDatabase(_database).Options, tenant);
        return (db, new ProductService(db, Microsoft.Extensions.Options.Options.Create(new CatalogOptions())));
    }

    [Fact]
    public async Task A_store_never_sees_another_stores_products()
    {
        var storeA = Guid.NewGuid();
        var storeB = Guid.NewGuid();
        await For(storeA).Service.CreateAsync(new CreateProductRequest("Store A Dress", 50_000, null, null, null));
        await For(storeB).Service.CreateAsync(new CreateProductRequest("Store B Hat", 20_000, null, null, null));

        var seenByA = await For(storeA).Service.ListPublishedAsync();
        var seenByB = await For(storeB).Service.ListPublishedAsync();

        Assert.Equal(["Store A Dress"], seenByA.Select(p => p.Title));
        Assert.Equal(["Store B Hat"], seenByB.Select(p => p.Title));
        Assert.Null(await For(storeB).Service.FindByHandleAsync("store-a-dress"));
    }

    [Fact]
    public async Task Same_handle_is_allowed_in_different_stores_but_not_twice_in_one()
    {
        var storeA = Guid.NewGuid();
        Assert.NotNull((await For(storeA).Service.CreateAsync(new("Hat", 100, null, null, null))).Product);
        Assert.NotNull((await For(Guid.NewGuid()).Service.CreateAsync(new("Hat", 100, null, null, null))).Product);
        Assert.NotNull((await For(storeA).Service.CreateAsync(new("Hat", 100, null, null, null))).Error);
    }

    [Fact]
    public async Task Saving_without_a_store_is_refused()
    {
        var (db, _) = For(null);
        db.Products.Add(new Product("Orphan", 100));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Without_a_store_no_products_are_visible()
    {
        await For(Guid.NewGuid()).Service.CreateAsync(new("Hat", 100, null, null, null));
        Assert.Empty(await For(null).Service.ListPublishedAsync());
    }

    [Theory]
    [InlineData("Shweshwe Wrap Dress", "shweshwe-wrap-dress")]
    [InlineData("  Rooibos & Honey!! ", "rooibos-honey")]
    [InlineData("!!!", "product")]
    public void Makes_url_handles(string title, string expected) => Assert.Equal(expected, Product.ToHandle(title));
}
