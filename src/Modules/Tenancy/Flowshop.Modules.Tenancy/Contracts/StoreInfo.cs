using Flowshop.BuildingBlocks.Messaging;

namespace Flowshop.Modules.Tenancy.Contracts;

/// <summary>Public, read-only view of a store that other modules and hosts may use.</summary>
public sealed record StoreInfo(
    Guid Id,
    string Name,
    string Subdomain,
    string ThemeName,
    IReadOnlyDictionary<string, string> ThemeSettings,
    bool ThemeChosen,
    string Currency,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? WentLiveAt,
    BusinessDetails? Business = null)
{
    public bool IsLive => Status == "Live";
}

/// <summary>Who the shopper is buying from: shown at checkout and printed on invoices.</summary>
public sealed record BusinessDetails(string? LegalName, string? VatNumber, string? Address, string? Email, string? Phone);

public sealed record CreateStoreRequest(string Name, string Subdomain);

public sealed record SubdomainAvailability(string Subdomain, bool Available, string? Reason);

/// <summary>Event: a store finished onboarding and is open to shoppers.</summary>
[MessageType("tenancy.store-went-live.v1")]
public sealed record StoreWentLive(Guid StoreId, string Name, string Subdomain, DateTimeOffset CreatedAt, DateTimeOffset WentLiveAt) : IMessage;
