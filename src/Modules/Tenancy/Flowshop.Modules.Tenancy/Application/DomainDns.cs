using System.Net;
using DnsClient;
using DnsClient.Protocol;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Tenancy.Application;

/// <summary>What DNS says about a merchant's domain right now.</summary>
public sealed record DnsFindings(bool OwnershipProved, bool PointsHere, string? Problem);

public interface IDomainDns
{
    Task<DnsFindings> CheckAsync(string hostname, string token, CancellationToken ct);
}

/// <summary>
/// Looks up the merchant's records through public DNS. Ownership: a TXT record at
/// _flowshop.{domain} containing "flowshop-verify={token}". Pointing: a CNAME to our target, or an
/// A record with one of our IP addresses.
/// </summary>
public sealed class DomainDns(IOptions<TenancyOptions> options) : IDomainDns
{
    public const string TxtPrefix = "_flowshop";

    private static readonly LookupClient Client = new(new LookupClientOptions
    {
        UseCache = false,          // the merchant just changed a record: ask afresh every time
        Timeout = TimeSpan.FromSeconds(5),
        Retries = 1,
        ThrowDnsErrors = false,
    });

    public static string TxtName(string hostname) => $"{TxtPrefix}.{hostname}";
    public static string TxtValue(string token) => $"flowshop-verify={token}";

    public async Task<DnsFindings> CheckAsync(string hostname, string token, CancellationToken ct)
    {
        var o = options.Value;
        if (o.TrustLocalhostDomains && hostname.EndsWith(".localhost", StringComparison.Ordinal))
            return new DnsFindings(true, true, null);

        try
        {
            var txt = await Client.QueryAsync(TxtName(hostname), QueryType.TXT, cancellationToken: ct);
            var owned = txt.Answers.TxtRecords().Any(r => r.Text.Any(t => t.Trim() == TxtValue(token)));

            var target = o.CustomDomainTarget.TrimEnd('.').ToLowerInvariant();
            var cname = await Client.QueryAsync(hostname, QueryType.CNAME, cancellationToken: ct);
            var cnames = cname.Answers.CnameRecords().Select(r => r.CanonicalName.Value.TrimEnd('.').ToLowerInvariant()).ToList();
            var points = cnames.Contains(target);
            if (!points && o.CustomDomainIps.Length > 0)
            {
                var a = await Client.QueryAsync(hostname, QueryType.A, cancellationToken: ct);
                var ours = o.CustomDomainIps.Select(ip => IPAddress.TryParse(ip, out var parsed) ? parsed : null).OfType<IPAddress>().ToHashSet();
                points = a.Answers.ARecords().Any(r => ours.Contains(r.Address));
            }

            string? problem = null;
            if (!owned) problem = $"We can't see the TXT record at {TxtName(hostname)} yet.";
            else if (!points) problem = cnames.Count > 0
                ? $"{hostname} points at {cnames[0]}, not {target}."
                : $"{hostname} doesn't point at Flowshop yet.";
            return new DnsFindings(owned, points, problem);
        }
        catch (DnsResponseException ex)
        {
            return new DnsFindings(false, false, $"DNS lookup failed ({ex.Code}). Try again in a few minutes.");
        }
    }
}
