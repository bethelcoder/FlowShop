using System.Text.Json;
using System.Text.RegularExpressions;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Payments.Contracts;
using Flowshop.Modules.Payments.Domain;
using Flowshop.Modules.Payments.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Payments.Application;

public sealed class PaymentMethodService(PaymentsDbContext db, IDataProtectionProvider protection, ITenantContext tenant, TimeProvider clock)
{
    private const string Purpose = "Flowshop.Payments.Credentials.v1";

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
        return (ToDto(method), []);
    }

    public async Task<bool> DisconnectAsync(PaymentProvider provider, CancellationToken ct = default) =>
        await db.PaymentMethods.Where(m => m.Provider == provider).ExecuteDeleteAsync(ct) > 0;

    /// <summary>For the checkout (Phase 4) only: the decrypted credentials of an enabled provider.</summary>
    public async Task<IReadOnlyDictionary<string, string>?> GetCredentialsAsync(PaymentProvider provider, CancellationToken ct = default)
    {
        var method = await db.PaymentMethods.AsNoTracking().FirstOrDefaultAsync(m => m.Provider == provider && m.Enabled, ct);
        if (method is null) return null;
        var all = new Dictionary<string, string>(method.PublicSettings);
        if (method.ProtectedSecrets is not null)
            foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string>>(Protector.Unprotect(method.ProtectedSecrets))!)
                all[k] = v;
        return all;
    }

    private static PaymentMethodDto ToDto(PaymentMethod m) =>
        new(m.Provider, Providers.Find(m.Provider)!.Name, m.Enabled, m.TestMode, m.PublicSettings, m.SecretHints, m.UpdatedAt);
}
