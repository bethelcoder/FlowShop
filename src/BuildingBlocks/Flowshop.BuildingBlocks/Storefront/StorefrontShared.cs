using Microsoft.AspNetCore.DataProtection;

namespace Flowshop.BuildingBlocks.Storefront;

/// <summary>Cached storefront pages are tagged per store so a change can clear exactly that store's pages.</summary>
public static class StorefrontPages
{
    public static string Tag(Guid storeId) => $"store:{storeId:N}";
}

/// <summary>
/// Signed, time-limited links that let a merchant see their store before it goes live.
/// Made by the Platform API, checked by the storefront: both read the same Data Protection keys.
/// </summary>
public sealed class PreviewTokens(IDataProtectionProvider provider, TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);
    public const string CookieName = "flowshop_preview";

    private ITimeLimitedDataProtector Protector =>
        provider.CreateProtector("Flowshop.Storefront.Preview.v1").ToTimeLimitedDataProtector();

    public string Create(Guid storeId) => Protector.Protect(storeId.ToString("N"), clock.GetUtcNow() + Lifetime);

    /// <summary>True only for an unexpired token made for this exact store.</summary>
    public bool IsValidFor(string? token, Guid storeId)
    {
        if (string.IsNullOrEmpty(token)) return false;
        try
        {
            return Protector.Unprotect(token, out var expires) == storeId.ToString("N") && expires > clock.GetUtcNow();
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false; // tampered, expired, or made with unknown keys
        }
    }
}
