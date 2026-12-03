using System.Text;
using Flowshop.BuildingBlocks.Persistence;

namespace Flowshop.Modules.Catalog.Domain;

public sealed class Product : ITenantOwned
{
    private Product() { } // EF

    public Product(string title, long priceCents, string? description = null, string? imageUrl = null)
    {
        Id = Guid.CreateVersion7();
        Title = title.Trim();
        Handle = ToHandle(title);
        PriceCents = priceCents;
        Description = description;
        ImageUrl = imageUrl;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string Title { get; private set; } = default!;
    /// <summary>URL slug, unique per store: /products/{handle}.</summary>
    public string Handle { get; private set; } = default!;
    public string? Description { get; private set; }
    /// <summary>Money as integer cents (ZAR) to avoid rounding errors.</summary>
    public long PriceCents { get; private set; }
    public long? CompareAtPriceCents { get; private set; }
    public string? ImageUrl { get; private set; }
    public bool Published { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }

    public void UseHandle(string handle) => Handle = ToHandle(handle);

    public static string ToHandle(string value)
    {
        var sb = new StringBuilder(value.Length);
        var lastWasDash = true;
        foreach (var ch in value.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch)) { sb.Append(ch); lastWasDash = false; }
            else if (!lastWasDash) { sb.Append('-'); lastWasDash = true; }
        }
        var handle = sb.ToString().TrimEnd('-');
        return handle.Length == 0 ? "product" : handle[..Math.Min(handle.Length, 100)];
    }
}
