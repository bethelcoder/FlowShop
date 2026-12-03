using Flowshop.BuildingBlocks.Email;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Identity.Application;
using Flowshop.Modules.Identity.Domain;
using Flowshop.Modules.Identity.Persistence;
using Flowshop.Modules.Tenancy.Contracts;
using Microsoft.Extensions.Options;

namespace Flowshop.Platform.Host;

/// <summary>
/// Tells the store's owners and admins that the store is open. The email itself is queued in the
/// Identity outbox, so it is retried independently if the mail server is down.
/// </summary>
public sealed class StoreWentLiveHandler(
    MembershipService memberships, FlowshopIdentityDbContext identityDb, IOptions<StorefrontOptions> storefront) : IMessageHandler<StoreWentLive>
{
    public async Task HandleAsync(StoreWentLive message, CancellationToken ct)
    {
        var url = storefront.Value.UrlFor(message.Subdomain);
        var members = await memberships.ListMembersAsync(message.StoreId, ct);
        foreach (var member in members.Where(m => m.Role is StoreRole.Owner or StoreRole.Admin))
        {
            identityDb.Enqueue(EmailLayout.Build(member.Email, $"{message.Name} is live",
            [
                $"Congratulations! {message.Name} is open for shoppers at {url}.",
                "Share the link on WhatsApp, Instagram and Facebook to get your first orders.",
            ], "Visit your store", url));
        }
        // Repeat-safe enough for now: a retry after a crash could send a second congratulations email.
        await identityDb.SaveChangesAsync(ct);
    }
}
