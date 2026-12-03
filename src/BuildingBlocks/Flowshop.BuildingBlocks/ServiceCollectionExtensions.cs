using Flowshop.BuildingBlocks.Persistence;
using Flowshop.BuildingBlocks.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Flowshop.BuildingBlocks;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers the per-request tenant context and the Postgres RLS session interceptor.</summary>
    public static IServiceCollection AddBuildingBlocks(this IServiceCollection services)
    {
        services.TryAddScoped<TenantContext>();
        services.TryAddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.TryAddScoped<TenantSessionInterceptor>();
        return services;
    }
}
