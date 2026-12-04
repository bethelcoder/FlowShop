using System.Security.Cryptography;

namespace Flowshop.Modules.Tenancy.Domain;

/// <summary>
/// A merchant-owned domain (e.g. www.mamaskitchen.co.za) connected to a store. Two DNS records do the work:
/// a TXT record proves the merchant controls the domain (so no other store can claim it), and a CNAME or
/// A record sends shoppers to us. Several stores may have the same domain pending; the first to prove
/// ownership gets it.
/// </summary>
public sealed class StoreDomain
{
    private StoreDomain() { } // EF

    public StoreDomain(Guid storeId, string hostname, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7();
        StoreId = storeId;
        Hostname = hostname;
        VerificationToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid StoreId { get; private set; }
    /// <summary>Lowercase ASCII (international names in punycode), no trailing dot.</summary>
    public string Hostname { get; private set; } = default!;
    /// <summary>Goes in the TXT record. Not secret (DNS is public), just unguessable before the merchant adds the domain.</summary>
    public string VerificationToken { get; private set; } = default!;
    public DateTimeOffset CreatedAt { get; private set; }
    /// <summary>When the TXT record was first seen. Once verified, a domain stays this store's until removed.</summary>
    public DateTimeOffset? VerifiedAt { get; private set; }
    /// <summary>Whether DNS sent the domain to us at the last check (needed before shoppers are redirected to it).</summary>
    public bool PointsHere { get; private set; }
    public bool IsPrimary { get; private set; }
    public DateTimeOffset? LastCheckedAt { get; private set; }
    public string? LastProblem { get; private set; }
    /// <summary>The background re-check that is due; older queued checks are ignored.</summary>
    public DateTimeOffset? NextCheckAt { get; private set; }

    public bool IsVerified => VerifiedAt is not null;
    /// <summary>Shoppers can be sent here: ours, and DNS points at us.</summary>
    public bool IsLive => IsVerified && PointsHere;

    public void RecordCheck(bool ownershipProved, bool pointsHere, string? problem, DateTimeOffset now)
    {
        if (ownershipProved) VerifiedAt ??= now;
        PointsHere = pointsHere;
        LastProblem = problem;
        LastCheckedAt = now;
    }

    public void ScheduleCheck(DateTimeOffset? at) => NextCheckAt = at;
    public void SetPrimary(bool primary) => IsPrimary = primary;
}
