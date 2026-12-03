namespace Flowshop.Modules.Tenancy.Contracts;

/// <summary>Public, read-only view of a store that other modules and hosts may use.</summary>
public sealed record StoreInfo(Guid Id, string Name, string Subdomain, string ThemeName, string Currency, string Status);

public sealed record CreateStoreRequest(string Name, string Subdomain);

public sealed record SubdomainAvailability(string Subdomain, bool Available, string? Reason);
