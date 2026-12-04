using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Flowshop.BuildingBlocks.Caching;
using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Modules.Tenancy.Contracts;
using Flowshop.Modules.Tenancy.Domain;
using Flowshop.Modules.Tenancy.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Tenancy.Application;

/// <summary>
/// Connects merchants' own domains to their stores. The store's address (<see cref="Store.CustomDomain"/>)
/// is the primary domain while it is live; if its DNS stops pointing at us, the store falls back to its
/// subdomain until it is fixed, so shoppers are never redirected to a dead address.
/// </summary>
public sealed partial class DomainService(TenancyDbContext db, IDomainDns dns, ICacheInvalidator cache,
    IOptions<TenancyOptions> options, TimeProvider clock)
{
    public const int MaxDomainsPerStore = 5;
    /// <summary>New domains are checked often while the merchant sets up DNS, then less often.</summary>
    private static readonly TimeSpan PendingInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LiveInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan StopCheckingPendingAfter = TimeSpan.FromDays(3);

    public async Task<IReadOnlyList<StoreDomainDto>> ListAsync(Guid storeId, CancellationToken ct = default)
    {
        var domains = await db.Domains.AsNoTracking().Where(d => d.StoreId == storeId).OrderBy(d => d.CreatedAt).ToListAsync(ct);
        return domains.Select(ToDto).ToList();
    }

    public async Task<(StoreDomainDto? Domain, string? Error)> AddAsync(Guid storeId, string input, CancellationToken ct = default)
    {
        var (hostname, error) = Normalize(input, options.Value.RootDomain);
        if (hostname is null) return (null, error);

        var mine = await db.Domains.Where(d => d.StoreId == storeId).ToListAsync(ct);
        if (mine.Any(d => d.Hostname == hostname)) return (null, $"{hostname} is already on your list.");
        if (mine.Count >= MaxDomainsPerStore) return (null, $"A store can have at most {MaxDomainsPerStore} domains.");
        if (await db.Domains.AnyAsync(d => d.Hostname == hostname && d.VerifiedAt != null, ct))
            return (null, $"{hostname} is already connected to another Flowshop store. If it's yours, contact support.");

        var now = clock.GetUtcNow();
        var domain = new StoreDomain(storeId, hostname, now);
        db.Domains.Add(domain);
        Schedule(domain, now + PendingInterval);
        await db.SaveChangesAsync(ct);
        return (ToDto(domain), null);
    }

    /// <summary>Looks at DNS now (the merchant pressed "Check", or a scheduled re-check).</summary>
    public async Task<(StoreDomainDto? Domain, string? Error)> CheckAsync(Guid storeId, Guid domainId, CancellationToken ct = default)
    {
        var domain = await db.Domains.FirstOrDefaultAsync(d => d.Id == domainId && d.StoreId == storeId, ct);
        if (domain is null) return (null, "Domain not found.");
        var error = await CheckAndSaveAsync(domain, ct);
        return (ToDto(domain), error);
    }

    /// <summary>Handles a scheduled <see cref="CheckDomain"/>. Stale or orphaned messages are ignored.</summary>
    public async Task RecheckAsync(CheckDomain message, CancellationToken ct = default)
    {
        var domain = await db.Domains.FirstOrDefaultAsync(d => d.Id == message.DomainId, ct);
        if (domain is null || domain.NextCheckAt != message.Due) return;
        await CheckAndSaveAsync(domain, ct);
    }

    public async Task<(StoreDomainDto? Domain, string? Error)> MakePrimaryAsync(Guid storeId, Guid domainId, CancellationToken ct = default)
    {
        var domains = await db.Domains.Where(d => d.StoreId == storeId).ToListAsync(ct);
        var domain = domains.FirstOrDefault(d => d.Id == domainId);
        if (domain is null) return (null, "Domain not found.");
        if (!domain.IsVerified) return (null, "Verify the domain first (add the TXT record, then check).");
        foreach (var d in domains) d.SetPrimary(d.Id == domainId);
        await SyncStoreAsync(storeId, domains, ct);
        await db.SaveChangesAsync(ct);
        await ForgetAsync(storeId, domains, ct);
        return (ToDto(domain), null);
    }

    public async Task<bool> RemoveAsync(Guid storeId, Guid domainId, CancellationToken ct = default)
    {
        var domains = await db.Domains.Where(d => d.StoreId == storeId).ToListAsync(ct);
        var domain = domains.FirstOrDefault(d => d.Id == domainId);
        if (domain is null) return false;
        db.Domains.Remove(domain);
        domains.Remove(domain);
        if (domain.IsPrimary && domains.FirstOrDefault(d => d.IsLive) is { } next) next.SetPrimary(true);
        await SyncStoreAsync(storeId, domains, ct);
        await db.SaveChangesAsync(ct);
        await ForgetAsync(storeId, [.. domains, domain], ct);
        return true;
    }

    /// <summary>
    /// For the TLS front door (Caddy's on-demand "ask"): only request certificates for domains that are
    /// ours to serve, so nobody can make us request certificates for arbitrary names.
    /// </summary>
    public async Task<bool> MayServeAsync(string host, CancellationToken ct = default)
    {
        var hostname = HostParser.Normalize(host);
        if (HostParser.GetSubdomain(hostname, options.Value.RootDomain) is { } sub)
            return await db.Stores.AnyAsync(s => s.Subdomain == sub, ct);
        return await db.Domains.AnyAsync(d => d.Hostname == hostname && d.VerifiedAt != null, ct);
    }

    // ---------------- helpers ----------------

    private async Task<string?> CheckAndSaveAsync(StoreDomain domain, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var findings = await dns.CheckAsync(domain.Hostname, domain.VerificationToken, ct);

        string? error = null;
        if (findings.OwnershipProved && !domain.IsVerified
            && await db.Domains.AnyAsync(d => d.Hostname == domain.Hostname && d.VerifiedAt != null && d.Id != domain.Id, ct))
        {
            error = $"{domain.Hostname} is already connected to another Flowshop store.";
            findings = findings with { OwnershipProved = false, Problem = error };
        }
        domain.RecordCheck(findings.OwnershipProved, findings.PointsHere, findings.Problem, now);

        var domains = await db.Domains.Where(d => d.StoreId == domain.StoreId).ToListAsync(ct);
        if (domain.IsLive && !domains.Any(d => d.IsPrimary)) domain.SetPrimary(true); // the first live domain becomes the address
        await SyncStoreAsync(domain.StoreId, domains, ct);

        var keepChecking = domain.IsVerified || now - domain.CreatedAt < StopCheckingPendingAfter;
        Schedule(domain, keepChecking ? now + (domain.IsVerified ? LiveInterval : PendingInterval) : null);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another store proved ownership at the same moment (unique index on verified hostnames).
            return $"{domain.Hostname} is already connected to another Flowshop store.";
        }
        await ForgetAsync(domain.StoreId, domains, ct);
        return error;
    }

    private void Schedule(StoreDomain domain, DateTimeOffset? at)
    {
        domain.ScheduleCheck(at);
        if (at is { } due) db.EnqueueDelayed(new CheckDomain(domain.Id, due), clock.GetUtcNow(), due);
    }

    /// <summary>The store's address is its primary domain while that is live; otherwise its subdomain.</summary>
    private async Task SyncStoreAsync(Guid storeId, List<StoreDomain> domains, CancellationToken ct)
    {
        var store = await db.Stores.FirstAsync(s => s.Id == storeId, ct);
        store.UseDomain(domains.FirstOrDefault(d => d.IsPrimary && d.IsLive)?.Hostname);
    }

    private async Task ForgetAsync(Guid storeId, IEnumerable<StoreDomain> domains, CancellationToken ct)
    {
        var subdomain = await db.Stores.AsNoTracking().Where(s => s.Id == storeId).Select(s => s.Subdomain).FirstOrDefaultAsync(ct);
        if (subdomain is not null) await cache.InvalidateAsync(StoreResolver.CacheKey($"{subdomain}.{options.Value.RootDomain}"), ct);
        foreach (var d in domains) await cache.InvalidateAsync(StoreResolver.CacheKey(d.Hostname), ct);
    }

    private StoreDomainDto ToDto(StoreDomain d)
    {
        var o = options.Value;
        var bare = IsBareDomain(d.Hostname);
        var records = new List<DnsRecordDto>
        {
            new("TXT", DomainDns.TxtName(d.Hostname), DomainDns.TxtValue(d.VerificationToken), "Proves the domain is yours", d.IsVerified),
        };
        if (!bare || o.CustomDomainIps.Length == 0)
            records.Add(new("CNAME", d.Hostname, o.CustomDomainTarget, "Sends shoppers to your store", d.PointsHere));
        if (o.CustomDomainIps.Length > 0)
            records.AddRange(o.CustomDomainIps.Select(ip => new DnsRecordDto(
                ip.Contains(':') ? "AAAA" : "A", d.Hostname, ip,
                bare ? "Sends shoppers to your store" : "Only if your DNS provider can't add a CNAME here", d.PointsHere)));
        return new StoreDomainDto(d.Id, d.Hostname, d.IsVerified, d.PointsHere, d.IsPrimary, d.IsLive, d.CreatedAt, d.LastCheckedAt, d.LastProblem, records);
    }

    /// <summary>Second-level suffixes where a "bare" domain has three labels (mamaskitchen.co.za).</summary>
    private static readonly string[] TwoLevelSuffixes = ["co.za", "org.za", "net.za", "web.za", "nom.za", "ac.za", "gov.za", "co.uk", "org.uk", "com.au", "co.ke", "co.zw", "co.bw", "com.na"];

    /// <summary>
    /// A bare (apex) domain can't have a CNAME, so it needs A records. A hint for the instructions only:
    /// the full public-suffix list isn't needed for that.
    /// </summary>
    public static bool IsBareDomain(string hostname)
    {
        var labels = hostname.Split('.').Length;
        return TwoLevelSuffixes.Any(s => hostname.EndsWith("." + s, StringComparison.Ordinal)) ? labels == 3 : labels == 2;
    }

    /// <summary>"https://WWW.Example.co.za/shop" → "www.example.co.za"; international names become punycode.</summary>
    public static (string? Hostname, string? Error) Normalize(string? input, string rootDomain)
    {
        var value = (input ?? "").Trim().ToLowerInvariant();
        if (value.Contains("://")) value = value[(value.IndexOf("://", StringComparison.Ordinal) + 3)..];
        value = value.Split('/', '?', '#')[0].TrimEnd('.');
        if (value.Contains(':')) return (null, "Leave out the port number.");
        if (IPAddress.TryParse(value, out _)) return (null, "Enter a domain name, not an IP address.");
        try
        {
            value = new IdnMapping().GetAscii(value);
        }
        catch (ArgumentException)
        {
            return (null, "That doesn't look like a domain name.");
        }
        if (value.Length > 253 || !DomainPattern().IsMatch(value)) return (null, "That doesn't look like a domain name (for example www.mystore.co.za).");
        var root = rootDomain.Trim().ToLowerInvariant();
        if (value == root || value.EndsWith("." + root, StringComparison.Ordinal))
            return (null, "That's a Flowshop address already. Enter a domain you bought.");
        return (value, null);
    }

    // Labels of letters, digits and inner hyphens; at least two labels; a top-level domain of letters (or punycode).
    [GeneratedRegex(@"^(?!-)[a-z0-9-]{1,63}(?<!-)(\.(?!-)[a-z0-9-]{1,63}(?<!-))*\.(?:[a-z]{2,63}|xn--[a-z0-9-]{1,59})$")]
    private static partial Regex DomainPattern();
}
