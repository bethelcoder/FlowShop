using System.Text.RegularExpressions;
using Flowshop.BuildingBlocks.Tenancy;
using Flowshop.Modules.Shipping.Contracts;
using Flowshop.Modules.Shipping.Domain;
using Flowshop.Modules.Shipping.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Shipping.Application;

/// <summary>A store's courier connections. The Bob Go key is encrypted at rest and never returned.</summary>
public sealed partial class ShippingSettingsService(ShippingDbContext db, IDataProtectionProvider protection, ITenantContext tenant, TimeProvider clock)
{
    private const string Purpose = "Flowshop.Shipping.Credentials.v1";
    public static readonly string[] Provinces =
        ["Eastern Cape", "Free State", "Gauteng", "KwaZulu-Natal", "Limpopo", "Mpumalanga", "Northern Cape", "North West", "Western Cape"];

    // Bound to the store: ciphertext copied onto another store's row can't be decrypted there.
    private IDataProtector Protector => protection.CreateProtector(Purpose, tenant.RequireTenantId().ToString());

    public async Task<ShippingSettingsDto> GetAsync(CancellationToken ct = default) =>
        ToDto(await db.Settings.AsNoTracking().FirstOrDefaultAsync(ct));

    /// <summary>For quoting: the decrypted key travels no further than the courier call.</summary>
    internal async Task<(ShippingSettings? Settings, string? BobGoKey)> LoadForQuotingAsync(CancellationToken ct)
    {
        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(ct);
        string? key = null;
        if (settings?.BobGoKeyProtected is { } value)
        {
            try { key = Protector.Unprotect(value); }
            catch (System.Security.Cryptography.CryptographicException) { key = null; } // keys rotated away: treat as not connected
        }
        return (settings, key);
    }

    public async Task<(ShippingSettingsDto? Settings, IReadOnlyList<string> Errors)> SaveAsync(SaveShippingSettingsRequest request, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var key = request.BobGoApiKey?.Trim();
        if (!string.IsNullOrEmpty(key) && (key.Length > 500 || !ApiKeyPattern().IsMatch(key)))
            errors.Add("That doesn't look like a Bob Go API key. Copy it from Bob Go → Settings → API keys.");
        if (request.DefaultWeightGrams is <= 0 or > ShippingRules.MaxWeightGrams) errors.Add("The default weight must be more than 0 kg and at most 1,000 kg.");
        var token = Clean(request.PargoMapToken);
        if (token is not null && (token.Length > 200 || !ApiKeyPattern().IsMatch(token))) errors.Add("That doesn't look like a Pargo map token.");

        ShipFromDto? from = null;
        if (request.ShipFrom is { } f && !IsBlank(f))
        {
            from = f with
            {
                Company = Clean(f.Company), Street = f.Street.Trim(), Suburb = Clean(f.Suburb), City = f.City.Trim(),
                Province = f.Province.Trim(), PostalCode = f.PostalCode.Trim(),
            };
            if (from.Street.Length is 0 or > 120) errors.Add("Enter the street address parcels are collected from.");
            if (from.City.Length is 0 or > 80) errors.Add("Enter the city or town parcels are collected from.");
            if (!Provinces.Contains(from.Province)) errors.Add("Choose the province parcels are collected from.");
            if (from.PostalCode.Length != 4 || !from.PostalCode.All(char.IsAsciiDigit)) errors.Add("Enter the 4-digit postal code parcels are collected from.");
            if (from.Company?.Length > 100 || from.Suburb?.Length > 80) errors.Add("Keep the company and suburb short.");
        }
        if (errors.Count > 0) return (null, errors);

        var settings = await db.Settings.FirstOrDefaultAsync(ct);
        if (settings is null)
        {
            settings = new ShippingSettings(clock.GetUtcNow());
            db.Settings.Add(settings);
        }
        if (request.DisconnectBobGo) settings.UseBobGoKey(null, null);
        else if (!string.IsNullOrEmpty(key)) settings.UseBobGoKey(Protector.Protect(key), "…" + key[^Math.Min(4, key.Length)..]);

        settings.Update(request.BobGoSandbox, from?.Company, from?.Street, from?.Suburb, from?.City, from?.Province, from?.PostalCode,
            request.DefaultWeightGrams, token, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return (ToDto(settings), []);
    }

    private static bool IsBlank(ShipFromDto f) =>
        string.IsNullOrWhiteSpace(f.Street) && string.IsNullOrWhiteSpace(f.City) && string.IsNullOrWhiteSpace(f.PostalCode) && string.IsNullOrWhiteSpace(f.Suburb);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static ShippingSettingsDto ToDto(ShippingSettings? s) => s is null
        ? new ShippingSettingsDto(false, null, false, null, ShippingRules.DefaultWeightGrams, null)
        : new ShippingSettingsDto(s.BobGoKeyProtected is not null, s.BobGoKeyHint, s.BobGoSandbox,
            s.HasShipFrom ? new ShipFromDto(s.ShipFromCompany, s.ShipFromStreet!, s.ShipFromSuburb, s.ShipFromCity!, s.ShipFromProvince!, s.ShipFromPostalCode!) : null,
            s.DefaultWeightGrams, s.PargoMapToken);

    // Keys and tokens: printable, no spaces (they end up in an HTTP header or a URL).
    [GeneratedRegex(@"^[A-Za-z0-9._\-+/=:]+$")]
    private static partial Regex ApiKeyPattern();
}
