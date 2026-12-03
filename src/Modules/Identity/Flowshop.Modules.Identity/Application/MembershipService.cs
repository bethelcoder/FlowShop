using Flowshop.BuildingBlocks.Email;
using Flowshop.BuildingBlocks.Messaging;
using System.Buffers.Text;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Flowshop.Modules.Identity.Contracts;
using Flowshop.Modules.Identity.Domain;
using Flowshop.Modules.Identity.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Identity.Application;

public sealed record Result<T>(T? Value, string? Error, bool Forbidden = false)
{
    public static Result<T> Ok(T value) => new(value, null);
    public static Result<T> Fail(string error) => new(default, error);
    public static Result<T> Deny(string error) => new(default, error, Forbidden: true);
}

public sealed class MembershipService(FlowshopIdentityDbContext db, TimeProvider clock)
{
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    public async Task<IReadOnlyList<MembershipDto>> GetMembershipsAsync(Guid userId, CancellationToken ct = default) =>
        await db.Memberships.AsNoTracking()
            .Where(m => m.UserId == userId)
            .OrderBy(m => m.CreatedAt)
            .Select(m => new MembershipDto(m.StoreId, m.Role))
            .ToListAsync(ct);

    public async Task<StoreRole?> GetRoleAsync(Guid userId, Guid storeId, CancellationToken ct = default) =>
        await db.Memberships.AsNoTracking()
            .Where(m => m.UserId == userId && m.StoreId == storeId)
            .Select(m => (StoreRole?)m.Role)
            .FirstOrDefaultAsync(ct);

    /// <summary>Called right after a merchant creates a store.</summary>
    public async Task AddOwnerAsync(Guid storeId, Guid userId, CancellationToken ct = default)
    {
        db.Memberships.Add(new StoreMembership(storeId, userId, StoreRole.Owner));
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<MemberDto>> ListMembersAsync(Guid storeId, CancellationToken ct = default) =>
        await (from m in db.Memberships.AsNoTracking()
               join u in db.Users.AsNoTracking() on m.UserId equals u.Id
               where m.StoreId == storeId
               orderby m.Role, m.CreatedAt
               select new MemberDto(u.Id, u.Email!, m.Role, m.CreatedAt))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PendingInvitationDto>> ListPendingInvitationsAsync(Guid storeId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        return await db.Invitations.AsNoTracking()
            .Where(i => i.StoreId == storeId && i.AcceptedAt == null && i.ExpiresAt > now)
            .OrderBy(i => i.CreatedAt)
            .Select(i => new PendingInvitationDto(i.Id, i.Email, i.Role, i.ExpiresAt))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Owners may invite Admins and Staff; Admins may invite Staff. Nobody can invite an Owner
    /// (ownership transfer is a separate, deliberate action).
    /// </summary>
    public async Task<Result<(StoreInvitation Invitation, string Token)>> InviteAsync(
        Guid storeId, Guid inviterId, StoreRole inviterRole, InviteRequest request, CancellationToken ct = default,
        Func<StoreInvitation, string, SendEmail>? email = null)
    {
        if (!IsValidEmail(request.Email)) return Result<(StoreInvitation, string)>.Fail("Enter a valid email address.");
        if (request.Role == StoreRole.Owner) return Result<(StoreInvitation, string)>.Fail("You can't invite another owner.");
        if (!CanAssign(inviterRole, request.Role))
            return Result<(StoreInvitation, string)>.Deny($"Your role can't invite {request.Role} members.");

        var normalized = request.Email.Trim().ToUpperInvariant();
        var alreadyMember = await (from m in db.Memberships
                                   join u in db.Users on m.UserId equals u.Id
                                   where m.StoreId == storeId && u.NormalizedEmail == normalized
                                   select m.Id).AnyAsync(ct);
        if (alreadyMember) return Result<(StoreInvitation, string)>.Fail("That person is already in this store.");

        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var invitation = new StoreInvitation(storeId, request.Email, request.Role, Hash(token), inviterId, clock.GetUtcNow(), InvitationLifetime);
        db.Invitations.Add(invitation);
        // Queued in the same transaction: the email is sent if and only if the invitation was saved.
        if (email is not null) db.Enqueue(email(invitation, token), clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return Result<(StoreInvitation, string)>.Ok((invitation, token));
    }

    /// <summary>The invite only works for the account whose email it was sent to.</summary>
    public async Task<Result<AcceptedInvitation>> AcceptAsync(Guid userId, string userEmail, string token, CancellationToken ct = default)
    {
        var tokenHash = string.IsNullOrWhiteSpace(token) ? null : Hash(token.Trim());
        var invitation = tokenHash is null
            ? null
            : await db.Invitations.FirstOrDefaultAsync(i => i.TokenHash == tokenHash, ct);

        var now = clock.GetUtcNow();
        if (invitation is null || !invitation.IsUsable(now))
            return Result<AcceptedInvitation>.Fail("This invitation is invalid or has expired. Ask for a new one.");
        if (!string.Equals(invitation.NormalizedEmail, userEmail.Trim().ToUpperInvariant(), StringComparison.Ordinal))
            return Result<AcceptedInvitation>.Deny("This invitation was sent to a different email address.");

        var existing = await db.Memberships.FirstOrDefaultAsync(m => m.StoreId == invitation.StoreId && m.UserId == userId, ct);
        if (existing is null) db.Memberships.Add(new StoreMembership(invitation.StoreId, userId, invitation.Role));
        invitation.MarkAccepted(now);
        await db.SaveChangesAsync(ct);

        return Result<AcceptedInvitation>.Ok(new(invitation.StoreId, existing?.Role ?? invitation.Role));
    }

    public async Task<Result<bool>> RemoveMemberAsync(Guid storeId, StoreRole actorRole, Guid actorId, Guid targetUserId, CancellationToken ct = default)
    {
        var target = await db.Memberships.FirstOrDefaultAsync(m => m.StoreId == storeId && m.UserId == targetUserId, ct);
        if (target is null) return Result<bool>.Fail("That person isn't in this store.");

        if (target.Role == StoreRole.Owner)
        {
            if (actorRole != StoreRole.Owner) return Result<bool>.Deny("Only an owner can remove an owner.");
            var owners = await db.Memberships.CountAsync(m => m.StoreId == storeId && m.Role == StoreRole.Owner, ct);
            if (owners <= 1) return Result<bool>.Fail("A store needs at least one owner.");
        }
        else if (targetUserId != actorId && !CanAssign(actorRole, target.Role))
        {
            return Result<bool>.Deny($"Your role can't remove {target.Role} members.");
        }

        db.Memberships.Remove(target);
        await db.SaveChangesAsync(ct);
        return Result<bool>.Ok(true);
    }

    public async Task<bool> RevokeInvitationAsync(Guid storeId, Guid invitationId, CancellationToken ct = default)
    {
        var invitation = await db.Invitations.FirstOrDefaultAsync(i => i.Id == invitationId && i.StoreId == storeId && i.AcceptedAt == null, ct);
        if (invitation is null) return false;
        db.Invitations.Remove(invitation);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public static bool CanAssign(StoreRole actor, StoreRole target) => actor switch
    {
        StoreRole.Owner => target is StoreRole.Admin or StoreRole.Staff,
        StoreRole.Admin => target is StoreRole.Staff,
        _ => false,
    };

    internal static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static bool IsValidEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= 256 && MailAddress.TryCreate(email.Trim(), out var a) && a.Address == email.Trim();
}
