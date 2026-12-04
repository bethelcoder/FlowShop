using System.Text.RegularExpressions;

namespace Flowshop.Modules.Tenancy.Application;

public static partial class SubdomainRules
{
    // Names that would clash with platform hosts or confuse shoppers.
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "www", "api", "admin", "app", "dashboard", "platform", "auth", "login", "account", "accounts",
        "mail", "email", "cdn", "assets", "static", "help", "support", "status", "docs", "blog", "billing", "checkout",
        "domains", // the CNAME target merchants point their own domains at (Tenancy:CustomDomainTarget)
    };

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{1,61}[a-z0-9])$")]
    private static partial Regex Pattern();

    /// <summary>Returns null when valid, otherwise a short reason a merchant can read.</summary>
    public static string? Validate(string? subdomain)
    {
        if (string.IsNullOrWhiteSpace(subdomain)) return "Choose a store address.";
        var value = subdomain.Trim().ToLowerInvariant();
        if (value.Length < 3) return "Use at least 3 characters.";
        if (!Pattern().IsMatch(value)) return "Use lowercase letters, numbers and hyphens, not at the start or end.";
        if (value.Contains("--")) return "Don't use two hyphens in a row.";
        if (Reserved.Contains(value)) return "That address is reserved.";
        return null;
    }
}
