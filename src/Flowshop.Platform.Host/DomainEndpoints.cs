using System.Security.Claims;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.BuildingBlocks.Storefront;
using Flowshop.Modules.Identity.Authorization;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;
using Microsoft.AspNetCore.OutputCaching;

namespace Flowshop.Platform.Host;

/// <summary>Dashboard → Settings → Domains: connect the merchant's own domain to their store.</summary>
public static class DomainEndpoints
{
    public static IServiceCollection AddDomainChecks(this IServiceCollection services) =>
        services.AddMessageHandler<CheckDomain, CheckDomainHandler>();

    public static IEndpointRouteBuilder MapDomainEndpoints(this IEndpointRouteBuilder app)
    {
        var domains = app.MapGroup("/api/store/domains").WithTags("Domains");

        domains.MapGet("/", async (ClaimsPrincipal user, DomainService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(user.CurrentStoreId()!.Value, ct)))
            .RequireAuthorization(StorePolicies.Member);

        domains.MapPost("/", async (AddDomainRequest request, ClaimsPrincipal user, DomainService service, CancellationToken ct) =>
        {
            var (domain, error) = await service.AddAsync(user.CurrentStoreId()!.Value, request.Hostname, ct);
            return domain is null ? Invalid(error!) : Results.Created($"/api/store/domains/{domain.Id}", domain);
        }).RequireAuthorization(StorePolicies.Admin);

        // A changed address changes every cached page's links and redirects: clear the store's pages.
        domains.MapPost("/{id:guid}/check", async (Guid id, ClaimsPrincipal user, DomainService service, IOutputCacheStore pages, CancellationToken ct) =>
        {
            var storeId = user.CurrentStoreId()!.Value;
            var (domain, error) = await service.CheckAsync(storeId, id, ct);
            if (domain is null) return Results.NotFound();
            await pages.EvictByTagAsync(StorefrontPages.Tag(storeId), ct);
            return error is null ? Results.Ok(domain) : Invalid(error);
        }).RequireAuthorization(StorePolicies.Admin);

        domains.MapPost("/{id:guid}/primary", async (Guid id, ClaimsPrincipal user, DomainService service, IOutputCacheStore pages, CancellationToken ct) =>
        {
            var storeId = user.CurrentStoreId()!.Value;
            var (domain, error) = await service.MakePrimaryAsync(storeId, id, ct);
            if (domain is null) return error == "Domain not found." ? Results.NotFound() : Invalid(error!);
            await pages.EvictByTagAsync(StorefrontPages.Tag(storeId), ct);
            return Results.Ok(domain);
        }).RequireAuthorization(StorePolicies.Admin);

        domains.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, DomainService service, IOutputCacheStore pages, CancellationToken ct) =>
        {
            var storeId = user.CurrentStoreId()!.Value;
            if (!await service.RemoveAsync(storeId, id, ct)) return Results.NotFound();
            await pages.EvictByTagAsync(StorefrontPages.Tag(storeId), ct);
            return Results.NoContent();
        }).RequireAuthorization(StorePolicies.Admin);

        return app;
    }

    private static IResult Invalid(string error) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["domain"] = [error] });
}

/// <summary>Scheduled DNS re-check: turns the redirect to the merchant's domain off (or on) as DNS changes.</summary>
public sealed class CheckDomainHandler(DomainService domains) : IMessageHandler<CheckDomain>
{
    public Task HandleAsync(CheckDomain message, CancellationToken ct) => domains.RecheckAsync(message, ct);
}
