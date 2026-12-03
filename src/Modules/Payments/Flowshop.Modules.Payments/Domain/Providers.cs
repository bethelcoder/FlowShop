namespace Flowshop.Modules.Payments.Domain;

public enum PaymentProvider
{
    PayFast = 1,
    Yoco = 2,
    Ozow = 3,
    /// <summary>Manual EFT: the shopper pays into the merchant's bank account; the merchant marks the order paid.</summary>
    BankTransfer = 4,
}

/// <summary>A field the merchant fills in to connect a provider. Secret fields are encrypted and never shown again.</summary>
public sealed record ProviderField(string Id, string Label, bool Secret, bool Required, string? Pattern = null, string? Help = null, string? Placeholder = null);

public sealed record ProviderDefinition(
    PaymentProvider Provider,
    string Name,
    string Description,
    bool SupportsTestMode,
    IReadOnlyList<ProviderField> Fields);

/// <summary>
/// What each gateway needs. Merchants use their own gateway accounts, so money goes straight to them
/// and Flowshop never holds it. Field rules are deliberately loose: the real check is the first test payment.
/// </summary>
public static class Providers
{
    public static readonly IReadOnlyList<ProviderDefinition> All =
    [
        new(PaymentProvider.PayFast, "PayFast", "Card, instant EFT, SnapScan, Zapper and more. Popular with small SA businesses.", true,
        [
            new("merchant_id", "Merchant ID", Secret: false, Required: true, Pattern: @"^\d{5,12}$", Help: "Numbers only. PayFast dashboard → Settings → Integration."),
            new("merchant_key", "Merchant key", Secret: true, Required: true, Pattern: @"^[A-Za-z0-9]{8,32}$"),
            new("passphrase", "Passphrase", Secret: true, Required: false, Pattern: @"^.{1,100}$", Help: "Recommended. Must match the passphrase set in PayFast."),
        ]),
        new(PaymentProvider.Yoco, "Yoco", "Online card payments with Yoco. Uses the secret key from the Yoco app.", false,
        [
            new("secret_key", "Secret key", Secret: true, Required: true, Pattern: @"^sk_(test|live)_[A-Za-z0-9]{8,}$",
                Help: "Starts with sk_test_ (testing) or sk_live_ (real payments).", Placeholder: "sk_live_…"),
        ]),
        new(PaymentProvider.Ozow, "Ozow", "Instant EFT and PayShap straight from the shopper's banking app.", true,
        [
            new("site_code", "Site code", Secret: false, Required: true, Pattern: @"^[A-Za-z0-9-]{3,20}$"),
            new("private_key", "Private key", Secret: true, Required: true, Pattern: @"^.{8,200}$"),
            new("api_key", "API key", Secret: true, Required: true, Pattern: @"^.{8,200}$"),
        ]),
        new(PaymentProvider.BankTransfer, "Bank transfer (EFT)", "Shoppers pay into your bank account and use their order number as the reference. You confirm payment yourself.", false,
        [
            new("bank_name", "Bank", Secret: false, Required: true, Pattern: @"^.{2,60}$", Placeholder: "e.g. Capitec, FNB, Standard Bank"),
            new("account_holder", "Account holder", Secret: false, Required: true, Pattern: @"^.{2,100}$"),
            new("account_number", "Account number", Secret: false, Required: true, Pattern: @"^\d{6,16}$", Help: "Numbers only."),
            new("branch_code", "Branch code", Secret: false, Required: true, Pattern: @"^\d{6}$", Help: "6 digits (universal branch code)."),
        ]),
    ];

    public static ProviderDefinition? Find(PaymentProvider provider) => All.FirstOrDefault(p => p.Provider == provider);
}
