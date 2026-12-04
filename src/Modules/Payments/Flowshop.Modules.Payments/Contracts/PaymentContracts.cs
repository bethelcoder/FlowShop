using Flowshop.Modules.Payments.Domain;

namespace Flowshop.Modules.Payments.Contracts;

public sealed record PaymentMethodDto(
    PaymentProvider Provider,
    string Name,
    bool Enabled,
    bool TestMode,
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyDictionary<string, string> SecretHints,
    DateTimeOffset UpdatedAt,
    /// <summary>Something the merchant should know about the connection (shown once, after saving).</summary>
    string? Notice = null);

/// <summary>Leave a secret field empty to keep the value already saved.</summary>
public sealed record ConnectPaymentRequest(Dictionary<string, string?> Fields, bool Enabled = true, bool TestMode = false);
