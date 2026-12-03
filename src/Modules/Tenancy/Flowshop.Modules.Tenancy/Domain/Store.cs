namespace Flowshop.Modules.Tenancy.Domain;

/// <summary>A merchant's store: the tenant every other module's data belongs to.</summary>
public sealed class Store
{
    private Store() { } // EF

    public Store(string name, string subdomain, string themeName = "starter")
    {
        Id = Guid.CreateVersion7();
        Name = name.Trim();
        Subdomain = subdomain.Trim().ToLowerInvariant();
        ThemeName = themeName;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = default!;
    public string Subdomain { get; private set; } = default!;
    /// <summary>Optional merchant-owned domain, e.g. shop.example.co.za (Phase 5).</summary>
    public string? CustomDomain { get; private set; }
    public string ThemeName { get; private set; } = "starter";
    public string Currency { get; private set; } = "ZAR";
    public StoreStatus Status { get; private set; } = StoreStatus.Onboarding;
    public DateTimeOffset CreatedAt { get; private set; }

    public void GoLive() => Status = StoreStatus.Live;
}

public enum StoreStatus
{
    Onboarding = 0,
    Live = 1,
    Suspended = 2,
}
