using System.Security.Cryptography;
using System.Text;
using Flowshop.Modules.Orders.Contracts;
using Flowshop.Modules.Orders.Domain;
using Flowshop.Modules.Orders.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Flowshop.Modules.Orders.Application;

/// <summary>
/// Shopper carts, keyed by a random token kept in an HttpOnly cookie. Holds only variant ids and quantities:
/// prices and stock are always read fresh from the catalogue when the cart is shown or checked out.
/// </summary>
public sealed class CartService(OrdersDbContext db, TimeProvider clock)
{
    public const int MaxLines = 50;
    public const int MaxQuantity = 99;

    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public async Task<IReadOnlyList<CartLineDto>> GetLinesAsync(string? token, CancellationToken ct = default) =>
        await FindAsync(token, ct) is { } cart ? ToDto(cart) : [];

    /// <returns>The cart token (a new one if the shopper had no cart yet) and the cart's lines.</returns>
    public async Task<(string Token, IReadOnlyList<CartLineDto> Lines, string? Error)> AddAsync(
        string? token, Guid variantId, int quantity, CancellationToken ct = default)
    {
        quantity = Math.Clamp(quantity, 1, MaxQuantity);
        var cart = await FindAsync(token, ct);
        if (cart is null)
        {
            token = NewToken();
            cart = new Cart(Hash(token), clock.GetUtcNow());
            db.Carts.Add(cart);
        }

        var line = cart.Lines.FirstOrDefault(l => l.VariantId == variantId);
        if (line is not null) line.Quantity = Math.Min(MaxQuantity, line.Quantity + quantity);
        else if (cart.Lines.Count >= MaxLines) return (token!, ToDto(cart), $"A cart can hold at most {MaxLines} different items.");
        else cart.Lines.Add(new CartLine { VariantId = variantId, Quantity = quantity });

        cart.Touch(clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return (token!, ToDto(cart), null);
    }

    /// <summary>Sets a line's quantity; 0 removes it.</summary>
    public async Task<IReadOnlyList<CartLineDto>> SetQuantityAsync(string? token, Guid variantId, int quantity, CancellationToken ct = default)
    {
        var cart = await FindAsync(token, ct);
        if (cart is null) return [];
        var line = cart.Lines.FirstOrDefault(l => l.VariantId == variantId);
        if (line is null) return ToDto(cart);

        if (quantity <= 0) cart.Lines.Remove(line);
        else line.Quantity = Math.Min(quantity, MaxQuantity);
        cart.Touch(clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return ToDto(cart);
    }

    /// <summary>Drops lines whose products were deleted or stopped selling.</summary>
    public async Task RemoveAsync(string? token, IReadOnlyCollection<Guid> variantIds, CancellationToken ct = default)
    {
        var cart = await FindAsync(token, ct);
        if (cart is null || variantIds.Count == 0) return;
        cart.Lines.RemoveAll(l => variantIds.Contains(l.VariantId));
        cart.Touch(clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }

    public async Task ClearAsync(string? token, CancellationToken ct = default)
    {
        var cart = await FindAsync(token, ct);
        if (cart is null) return;
        db.Carts.Remove(cart);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Cart?> FindAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100) return null;
        var hash = Hash(token);
        return await db.Carts.FirstOrDefaultAsync(c => c.TokenHash == hash, ct);
    }

    private static List<CartLineDto> ToDto(Cart cart) => cart.Lines.Select(l => new CartLineDto(l.VariantId, l.Quantity)).ToList();

    internal static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
