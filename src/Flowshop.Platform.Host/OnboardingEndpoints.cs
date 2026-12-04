using Microsoft.Extensions.Options;
using System.Security.Claims;
using Flowshop.Modules.Identity.Application;
using Flowshop.Modules.Identity.Authorization;
using Flowshop.Modules.Identity.Domain;
using Flowshop.Modules.Tenancy.Application;
using Flowshop.Modules.Tenancy.Contracts;

namespace Flowshop.Platform.Host;

/// <param name="StoreUrl">Where shoppers find the store: its own domain when one is live, otherwise the subdomain.</param>
public sealed record MyStoreDto(Guid Id, string Name, string Subdomain, string Status, StoreRole Role, string StoreUrl);

/// <summary>
/// Endpoints that need both Tenancy (stores) and Identity (who is signed in, memberships).
/// They live in the host so the two modules never depend on each other.
/// </summary>
public static class OnboardingEndpoints
{
    public static IEndpointRouteBuilder MapOnboardingEndpoints(this IEndpointRouteBuilder app)
    {
        var stores = app.MapGroup("/api/stores").WithTags("Stores").RequireAuthorization();

        // Create a store; the signed-in merchant becomes its Owner.
        stores.MapPost("/", async (CreateStoreRequest request, ClaimsPrincipal user, StoreService storeService,
            MembershipService memberships, IOptions<StorefrontOptions> storefront, ILogger<MyStoreDto> logger, CancellationToken ct) =>
        {
            var userId = user.UserId()!.Value;
            var (store, error) = await storeService.CreateStoreAsync(request, ct);
            if (store is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["store"] = [error!] });

            try
            {
                await memberships.AddOwnerAsync(store.Id, userId, ct);
            }
            catch (Exception ex)
            {
                // Two module databases, no shared transaction: undo the store so no orphan is left behind.
                logger.LogError(ex, "Could not add owner to new store {StoreId}; removing the store", store.Id);
                await storeService.DeleteAsync(store.Id, CancellationToken.None);
                throw;
            }

            return Results.Created($"/api/stores/{store.Id}",
                new MyStoreDto(store.Id, store.Name, store.Subdomain, store.Status, StoreRole.Owner, storefront.Value.UrlFor(store)));
        });

        // The stores the signed-in merchant can work in (for the dashboard's store switcher).
        stores.MapGet("/mine", async (ClaimsPrincipal user, StoreService storeService, MembershipService memberships,
            IOptions<StorefrontOptions> storefront, CancellationToken ct) =>
        {
            var mine = await memberships.GetMembershipsAsync(user.UserId()!.Value, ct);
            var roles = mine.ToDictionary(m => m.StoreId, m => m.Role);
            var infos = await storeService.FindManyAsync(roles.Keys, ct);
            return Results.Ok(infos.Select(s => new MyStoreDto(s.Id, s.Name, s.Subdomain, s.Status, roles[s.Id], storefront.Value.UrlFor(s))));
        });

        return app;
    }
}
