using System.Text.Json;
using System.Text.RegularExpressions;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Payments.Contracts;
using Flowshop.Modules.Payments.Domain;
using Flowshop.Modules.Payments.Gateways;
using Flowshop.Modules.Payments.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Payments.Application;

public sealed class PaymentMethodService(
    PaymentsDbContext db, IDataProtectionProvider protection, ITenantContext tenant, TimeProvider clock,
    YocoGateway yoco, IOptions<PaymentsOptions> paymentsOptions)
{
    private const string Purpose = "Flowshop.Payments.Credentials.v1";
    /// <summary>Stored with the other secrets: the key Yoco gave us to check its webhooks.</summary>
    public const string YocoWebhookSecret = "webhook_secret";

    // Bound to the store: ciphertext copied onto another store's row can't be decrypted there.
    private IDataProtector Protector => protection.CreateProtector(Purpose, tenant.RequireTenantId().ToString());

    public async Task<IReadOnlyList<PaymentMethodDto>> ListAsync(CancellationToken ct = default) =>
        (await db.PaymentMethods.AsNoTracking().OrderBy(m => m.CreatedAt).ToListAsync(ct)).Select(ToDto).ToList();

    public Task<int> CountEnabledAsync(CancellationToken ct = default) => db.PaymentMethods.CountAsync(m => m.Enabled, ct);

    public async Task<(PaymentMethodDto? Method, IReadOnlyList<string> Errors)> ConnectAsync(
        PaymentProvider provider, ConnectPaymentRequest request, CancellationToken ct = default)
    {
        var definition = Providers.Find(provider);
        if (definition is null) return (null, ["Unknown payment provider."]);

        var existing = await db.PaymentMethods.FirstOrDefaultAsync(m => m.Provider == provider, ct);
        var oldSecrets = existing?.ProtectedSecrets is { } protectedValue
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(Protector.Unprotect(protectedValue)) ?? new()
            : new Dictionary<string, string>();

        var errors = new List<string>();
        var publicSettings = new Dictionary<string, string>();
        var secrets = new Dictionary<string, string>();
        var hints = new Dictionary<string, string>();

        foreach (var field in definition.Fields)
        {
            var value = request.Fields.TryGetValue(field.Id, out var v) ? v?.Trim() : null;

            // Secrets: empty means "keep what's saved".
            if (field.Secret && string.IsNullOrEmpty(value) && oldSecrets.TryGetValue(field.Id, out var saved)) value = saved;

            if (string.IsNullOrEmpty(value))
            {
                if (field.Required) errors.Add($"{field.Label} is required.");
                continue;
            }
            if (field.Pattern is not null && !Regex.IsMatch(value, field.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(50)))
            {
                errors.Add($"{field.Label} doesn't look right.{(field.Help is null ? "" : " " + field.Help)}");
                continue;
            }

            if (field.Secret)
            {
                secrets[field.Id] = value;
                hints[field.Id] = "••••" + (value.Length > 8 ? value[^4..] : "");
            }
            else publicSettings[field.Id] = value;
        }

        if (errors.Count > 0) return (null, errors);

        string? notice = null;
        if (provider == PaymentProvider.Yoco)
        {
            // Yoco confirms payments with a signed webhook. Register ours once per key and keep the signing secret.
            var sameKey = oldSecrets.GetValueOrDefault("secret_key") == secrets.GetValueOrDefault("secret_key");
            if (sameKey && oldSecrets.TryGetValue(YocoWebhookSecret, out var savedSecret)) secrets[YocoWebhookSecret] = savedSecret;
            else
            {
                var url = paymentsOptions.Value.NotifyUrl(provider.ToString(), tenant.RequireTenantId());
                if (!url.StartsWith("https://", StringComparison.Ordinal))
                    notice = "Saved. Yoco can only confirm payments once Flowshop runs on a public https address (Payments:WebhookBaseUrl).";
                else
                {
                    var (secret, error) = await yoco.RegisterWebhookAsync(secrets["secret_key"], url, ct);
                    if (secret is null) return (null, [$"Couldn't connect Yoco payment confirmations: {error}"]);
                    secrets[YocoWebhookSecret] = secret;
                }
            }
        }

        // Yoco says which mode a key is for in the key itself.
        var testMode = provider == PaymentProvider.Yoco
            ? secrets.GetValueOrDefault("secret_key", "").StartsWith("sk_test_", StringComparison.Ordinal)
            : definition.SupportsTestMode && request.TestMode;

        var method = existing ?? new PaymentMethod(provider, clock.GetUtcNow());
        if (existing is null) db.PaymentMethods.Add(method);
        method.Update(request.Enabled, testMode, publicSettings,
            secrets.Count == 0 ? null : Protector.Protect(JsonSerializer.Serialize(secrets)),
            hints, clock.GetUtcNow());

        await db.SaveChangesAsync(ct);
        return (ToDto(method) with { Notice = notice }, []);
    }

    public async Task<bool> DisconnectAsync(PaymentProvider provider, CancellationToken ct = default) =>
        await db.PaymentMethods.Where(m => m.Provider == provider).ExecuteDeleteAsync(ct) > 0;

    /// <summary>For checkout and webhooks only: the decrypted credentials of a provider, and whether it is in test mode.</summary>
    public async Task<(IReadOnlyDictionary<string, string> Credentials, bool TestMode)?> GetConnectionAsync(
        PaymentProvider provider, CancellationToken ct = default, bool includeDisabled = false)
    {
        var method = await db.PaymentMethods.AsNoTracking().FirstOrDefaultAsync(m => m.Provider == provider && (includeDisabled || m.Enabled), ct);
        if (method is null) return null;
        var all = new Dictionary<string, string>(method.PublicSettings);
        if (method.ProtectedSecrets is not null)
            foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string>>(Protector.Unprotect(method.ProtectedSecrets))!)
                all[k] = v;
        return (all, method.TestMode);
    }

    public async Task<IReadOnlyDictionary<string, string>?> GetCredentialsAsync(PaymentProvider provider, CancellationToken ct = default) =>
        (await GetConnectionAsync(provider, ct))?.Credentials;

    private static PaymentMethodDto ToDto(PaymentMethod m) =>
        new(m.Provider, Providers.Find(m.Provider)!.Name, m.Enabled, m.TestMode, m.PublicSettings, m.SecretHints, m.UpdatedAt);
}
