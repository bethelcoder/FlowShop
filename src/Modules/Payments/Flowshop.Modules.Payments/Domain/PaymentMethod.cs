using Flowshop.BuildingBlocks.Persistence;

namespace Flowshop.Modules.Payments.Domain;

/// <summary>A store's connection to one payment provider.</summary>
public sealed class PaymentMethod : ITenantOwned
{
    private PaymentMethod() { } // EF

    public PaymentMethod(PaymentProvider provider, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7();
        Provider = provider;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public PaymentProvider Provider { get; private set; }
    public bool Enabled { get; private set; }
    /// <summary>Sandbox / test payments only (PayFast sandbox, Ozow test mode, Yoco sk_test_ keys).</summary>
    public bool TestMode { get; private set; }
    /// <summary>Non-secret values (merchant id, bank details shoppers will see).</summary>
    public Dictionary<string, string> PublicSettings { get; private set; } = new();
    /// <summary>Secret values as Data Protection ciphertext (bound to this store). Never sent to the browser.</summary>
    public string? ProtectedSecrets { get; private set; }
    /// <summary>"••••1234" style hints so merchants can tell which key is saved.</summary>
    public Dictionary<string, string> SecretHints { get; private set; } = new();
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void Update(bool enabled, bool testMode, Dictionary<string, string> publicSettings,
        string? protectedSecrets, Dictionary<string, string> secretHints, DateTimeOffset now)
    {
        Enabled = enabled;
        TestMode = testMode;
        PublicSettings = publicSettings;
        ProtectedSecrets = protectedSecrets;
        SecretHints = secretHints;
        UpdatedAt = now;
    }
}
