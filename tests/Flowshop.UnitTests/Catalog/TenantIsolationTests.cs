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
        Assert.NotNull((await For(storeA).Service.CreateAsync(new("Hat", 100, null, null, null))).Errors.FirstOrDefault());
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

public class ProductVariantTests
{
    private ProductService Service()
    {
        var tenant = new TenantContext();
        tenant.SetTenant(Guid.NewGuid());
        var db = new CatalogDbContext(new DbContextOptionsBuilder<CatalogDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, tenant);
        return new ProductService(db, Microsoft.Extensions.Options.Options.Create(new CatalogOptions()));
    }

    [Fact]
    public async Task Options_without_variants_make_every_combination()
    {
        var (product, errors) = await Service().CreateAsync(new CreateProductRequest("Tee", 25_000, null, null, null,
            Options: [new ProductOptionDto("Size", ["S", "M", "L"]), new ProductOptionDto("Colour", ["Black", "White"])]));
        Assert.Empty(errors);
        Assert.Equal(6, product!.Variants.Count);
        Assert.Contains(product.Variants, v => v.Title == "M / White");
        Assert.All(product.Variants, v => Assert.Equal(25_000, v.PriceCents));
    }

    [Fact]
    public async Task Price_is_the_cheapest_variant_and_stock_decides_availability()
    {
        var (product, errors) = await Service().CreateAsync(new CreateProductRequest("Candle", 0, null, null, null,
            Options: [new ProductOptionDto("Scent", ["Fynbos", "Rooibos"])],
            Variants: [new VariantInput(null, "Fynbos", null, null, 18_000, TrackInventory: true, InventoryQuantity: 0),
                       new VariantInput(null, "Rooibos", null, null, 15_000, TrackInventory: true, InventoryQuantity: 3)]));
        Assert.Empty(errors);
        Assert.Equal(15_000, product!.PriceCents);
        Assert.True(product.Available);
        Assert.False(product.Variants.Single(v => v.Option1 == "Fynbos").Available);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100_000_001)]
    public async Task Rejects_impossible_prices(long price) =>
        Assert.NotEmpty((await Service().CreateAsync(new CreateProductRequest("Bad", price, null, null, null))).Errors);

    [Fact]
    public async Task Rejects_variants_that_do_not_match_the_options()
    {
        var (_, errors) = await Service().CreateAsync(new CreateProductRequest("Tee", 100, null, null, null,
            Options: [new ProductOptionDto("Size", ["S"])],
            Variants: [new VariantInput(null, "XXL", null, null, 100)]));
        Assert.NotEmpty(errors);
    }
}
