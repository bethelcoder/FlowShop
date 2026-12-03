using Microsoft.AspNetCore.Identity;

namespace Flowshop.Modules.Identity.Domain;

/// <summary>A person who runs or works in one or more stores (not a shopper).</summary>
public sealed class MerchantUser : IdentityUser<Guid>
{
    public MerchantUser()
    {
        Id = Guid.CreateVersion7();
        SecurityStamp = Guid.NewGuid().ToString();
    }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum StoreRole
{
    /// <summary>Full control, including billing and removing the store. At least one per store.</summary>
    Owner = 0,
    /// <summary>Runs the store and manages staff.</summary>
    Admin = 1,
    /// <summary>Day-to-day work: products and orders.</summary>
    Staff = 2,
}

/// <summary>Links a merchant user to a store with a role. A user can belong to many stores.</summary>
public sealed class StoreMembership
{
    private StoreMembership() { } // EF

    public StoreMembership(Guid storeId, Guid userId, StoreRole role)
    {
        Id = Guid.CreateVersion7();
        StoreId = storeId;
        UserId = userId;
        Role = role;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }
    public Guid StoreId { get; private set; }
    public Guid UserId { get; private set; }
    public StoreRole Role { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}

/// <summary>
/// An invitation to join a store. Only a SHA-256 hash of the token is stored, so a database leak
/// does not hand out working invite links.
/// </summary>
public sealed class StoreInvitation
{
    private StoreInvitation() { } // EF

    public StoreInvitation(Guid storeId, string email, StoreRole role, string tokenHash, Guid invitedByUserId, DateTimeOffset now, TimeSpan validFor)
    {
        Id = Guid.CreateVersion7();
        StoreId = storeId;
        Email = email.Trim();
        NormalizedEmail = Email.ToUpperInvariant();
        Role = role;
        TokenHash = tokenHash;
        InvitedByUserId = invitedByUserId;
        CreatedAt = now;
        ExpiresAt = CreatedAt + validFor;
    }

    public Guid Id { get; private set; }
    public Guid StoreId { get; private set; }
    public string Email { get; private set; } = default!;
    public string NormalizedEmail { get; private set; } = default!;
    public StoreRole Role { get; private set; }
    public string TokenHash { get; private set; } = default!;
    public Guid InvitedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }

    public bool IsUsable(DateTimeOffset now) => AcceptedAt is null && now < ExpiresAt;
    public void MarkAccepted(DateTimeOffset now) => AcceptedAt = now;
}
