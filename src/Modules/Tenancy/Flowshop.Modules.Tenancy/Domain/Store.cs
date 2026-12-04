namespace Flowshop.Modules.Tenancy.Domain;

/// <summary>A merchant's store: the tenant every other module's data belongs to.</summary>
public sealed class Store
{
    private Store() { } // EF

    public Store(string name, string subdomain, DateTimeOffset now, string themeName = "starter")
    {
        Id = Guid.CreateVersion7();
        Name = name.Trim();
        Subdomain = subdomain.Trim().ToLowerInvariant();
        ThemeName = themeName;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = default!;
    public string Subdomain { get; private set; } = default!;
    /// <summary>
    /// The merchant's primary domain while it is live (verified, and DNS points at us): the store's
    /// address for shoppers. Kept in step with <see cref="StoreDomain"/> by DomainService.
    /// </summary>
    public string? CustomDomain { get; private set; }
    public string ThemeName { get; private set; } = "starter";
    /// <summary>Values for the theme's settings (colours, announcement ...), already validated by the Themes module.</summary>
    public Dictionary<string, string> ThemeSettings { get; private set; } = new();
    /// <summary>When the merchant confirmed a look for the store (an onboarding step).</summary>
    public DateTimeOffset? ThemeChosenAt { get; private set; }
    public string Currency { get; private set; } = "ZAR";
    public StoreStatus Status { get; private set; } = StoreStatus.Onboarding;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? WentLiveAt { get; private set; }

    // Business details: printed on invoices and shown to shoppers at checkout.
    public string? LegalName { get; private set; }
    /// <summary>SARS VAT registration number (10 digits, starting with 4). Set = invoices are tax invoices.</summary>
    public string? VatNumber { get; private set; }
    public string? BusinessAddress { get; private set; }
    public string? ContactEmail { get; private set; }
    public string? ContactPhone { get; private set; }

    public void UpdateBusinessDetails(string? legalName, string? vatNumber, string? address, string? email, string? phone)
    {
        LegalName = legalName;
        VatNumber = vatNumber;
        BusinessAddress = address;
        ContactEmail = email;
        ContactPhone = phone;
    }

    public void UseDomain(string? hostname) => CustomDomain = hostname;

    public void ChooseTheme(string themeName, IReadOnlyDictionary<string, string> settings, DateTimeOffset now)
    {
        ThemeName = themeName;
        ThemeSettings = new Dictionary<string, string>(settings);
        ThemeChosenAt ??= now;
    }

    /// <returns>False when the store was not in onboarding (already live, or suspended).</returns>
    public bool GoLive(DateTimeOffset now)
    {
        if (Status != StoreStatus.Onboarding) return false;
        Status = StoreStatus.Live;
        WentLiveAt = now;
        return true;
    }
}

public enum StoreStatus
{
    Onboarding = 0,
    Live = 1,
    Suspended = 2,
}
