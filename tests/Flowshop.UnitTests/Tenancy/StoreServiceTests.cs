using Flowshop.BuildingBlocks.Caching;
using Microsoft.Extensions.Options;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Tenancy.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.UnitTests.Tenancy;

public class StoreServiceTests
{
    private static StoreService NewService() =>
        new(new TenancyDbContext(new DbContextOptionsBuilder<TenancyDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options),
            new NoCache(), Options.Create(new TenancyOptions()), TimeProvider.System);

    private sealed class NoCache : ICacheInvalidator
    {
        public List<string> Invalidated { get; } = [];
        public Task InvalidateAsync(string key, CancellationToken ct = default) { Invalidated.Add(key); return Task.CompletedTask; }
    }

    [Fact]
    public async Task Creates_a_store_with_a_normalized_subdomain()
    {
        var (store, error) = await NewService().CreateStoreAsync(new CreateStoreRequest("Acme Shoes", "  Acme-Shoes "));

        Assert.Null(error);
        Assert.NotNull(store);
        Assert.Equal("acme-shoes", store.Subdomain);
        Assert.Equal("ZAR", store.Currency);
        Assert.Equal("Onboarding", store.Status);
    }

    [Fact]
    public async Task Refuses_a_taken_subdomain()
    {
        var service = NewService();
        await service.CreateStoreAsync(new CreateStoreRequest("First", "acme"));

        var (store, error) = await service.CreateStoreAsync(new CreateStoreRequest("Second", "acme"));

        Assert.Null(store);
        Assert.Equal("That address is already taken.", error);
        Assert.False((await service.CheckSubdomainAsync("ACME")).Available);
    }

    [Fact]
    public async Task Refuses_an_empty_name() =>
        Assert.NotNull((await NewService().CreateStoreAsync(new CreateStoreRequest(" ", "acme"))).Error);
}
