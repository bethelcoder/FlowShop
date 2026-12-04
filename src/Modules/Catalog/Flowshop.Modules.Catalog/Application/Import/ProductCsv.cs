using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Flowshop.Modules.Catalog.Contracts;
using Flowshop.Modules.Catalog.Domain;

namespace Flowshop.Modules.Catalog.Application.Import;

/// <summary>One product read from the file. Images are still the old store's URLs (copied later, in the background).</summary>
public sealed record ImportedProduct(
    int Row,
    string Title,
    string? Handle,
    string? Description,
    ProductStatus Status,
    List<ProductOptionDto> Options,
    List<VariantInput> Variants,
    List<ProductImageDto> Images,
    List<string> Collections,
    string? SeoTitle,
    string? SeoDescription,
    /// <summary>Shipping weight of one unit (the heaviest variant's, so quotes never come out too low).</summary>
    int? WeightGrams = null);

/// <summary>Something the merchant should know about a row: skipped, or changed to fit.</summary>
public sealed record ImportIssue(int Row, string Product, string Message);

public sealed record ParsedCatalog(string Format, List<ImportedProduct> Products, List<ImportIssue> Warnings);

/// <summary>
/// Reads product exports from Shopify (Products → Export) and WooCommerce (Products → Export), so
/// merchants can move their catalogue without retyping it. Written from the public column layouts of
/// both exports; unknown columns are ignored.
/// </summary>
public static partial class ProductCsv
{
    public const int MaxRows = 20_000;
    public const string Shopify = "Shopify";
    public const string WooCommerce = "WooCommerce";

    public static ParsedCatalog Read(byte[] file)
    {
        var table = new CsvTable(Csv.Parse(Csv.Decode(file), MaxRows));
        if (table.Has("Handle") && table.Has("Title")) return ReadShopify(table);
        if (table.Has("Name") && table.Has("Type") && (table.Has("Regular price") || table.Has("SKU"))) return ReadWooCommerce(table);
        throw new FormatException(
            "We didn't recognise this file. Use the product export from Shopify (Products → Export) or WooCommerce (Products → Export), saved as CSV.");
    }

    // ---------------- Shopify ----------------

    private static ParsedCatalog ReadShopify(CsvTable t)
    {
        var products = new List<ImportedProduct>();
        var warnings = new List<ImportIssue>();

        // Rows for one product share its Handle: the first has the product's details, the rest add
        // variants and/or extra photos.
        var groups = t.Rows.Select((row, i) => (Row: row, Number: i + 2))
            .Where(x => t.Get(x.Row, "Handle") is not null)
            .GroupBy(x => t.Get(x.Row, "Handle")!, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var rows = group.ToList();
            var (first, number) = rows.FirstOrDefault(x => t.Get(x.Row, "Title") is not null);
            if (first is null)
            {
                warnings.Add(new(rows[0].Number, group.Key, "Skipped: no title."));
                continue;
            }
            var title = t.Get(first, "Title")!;
            if (string.Equals(t.Get(first, "Gift Card"), "true", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(new(number, title, "Skipped: gift cards aren't supported yet."));
                continue;
            }

            var optionNames = new[] { "Option1 Name", "Option2 Name", "Option3 Name" }.Select(c => t.Get(first, c)).ToList();
            var images = new List<(int Position, ProductImageDto Image)>();
            var variants = new List<VariantInput>();
            var weights = new List<int?>();

            foreach (var (row, _) in rows)
            {
                if (t.Get(row, "Image Src") is { } src)
                {
                    var position = int.TryParse(t.Get(row, "Image Position"), out var p) ? p : int.MaxValue;
                    images.Add((position, new ProductImageDto(src, t.Get(row, "Image Alt Text"))));
                }
                if (t.Get(row, "Variant Image") is { } variantImage) images.Add((int.MaxValue, new ProductImageDto(variantImage, null)));

                if (t.Get(row, "Option1 Value", "Variant Price", "Variant SKU") is null) continue; // a photo-only row
                weights.Add(Grams(t.Get(row, "Variant Grams"), 1));
                var price = Cents(t.Get(row, "Variant Price"));
                if (price is null) warnings.Add(new(number, title, "A variant has no price; it was set to R0. Check it before publishing."));
                var quantity = int.TryParse(t.Get(row, "Variant Inventory Qty", "Inventory Qty", "Inventory quantity"), out var q) ? Math.Max(0, q) : (int?)null;
                var tracker = t.Get(row, "Variant Inventory Tracker");
                var track = quantity is not null && (tracker is null || tracker.Equals("shopify", StringComparison.OrdinalIgnoreCase));
                variants.Add(new VariantInput(null,
                    t.Get(row, "Option1 Value"), t.Get(row, "Option2 Value"), t.Get(row, "Option3 Value"),
                    price ?? 0, CompareAt(Cents(t.Get(row, "Variant Compare At Price")), price ?? 0),
                    t.Get(row, "Variant SKU"), track, quantity ?? 0));
            }

            // A product without options is exported as option "Title" = "Default Title".
            var options = new List<ProductOptionDto>();
            var isDefault = variants.Count <= 1 && (optionNames[0] is null || (optionNames[0] == "Title" && variants.FirstOrDefault()?.Option1 == "Default Title"));
            if (isDefault)
            {
                variants = variants.Take(1).Select(v => v with { Option1 = null, Option2 = null, Option3 = null }).ToList();
            }
            else
            {
                for (var i = 0; i < 3; i++)
                {
                    if (optionNames[i] is not { } name) continue;
                    var values = variants.Select(v => i switch { 0 => v.Option1, 1 => v.Option2, _ => v.Option3 })
                        .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (values.Count > 0) options.Add(new ProductOptionDto(name, values));
                }
            }
            if (variants.Count == 0)
            {
                warnings.Add(new(number, title, "Skipped: no price or variants."));
                continue;
            }

            var status = t.Get(first, "Status")?.ToLowerInvariant() switch
            {
                "active" => ProductStatus.Active,
                "archived" => ProductStatus.Archived,
                "draft" => ProductStatus.Draft,
                _ => string.Equals(t.Get(first, "Published"), "true", StringComparison.OrdinalIgnoreCase) ? ProductStatus.Active : ProductStatus.Draft,
            };

            products.Add(new ImportedProduct(number, title, group.Key, HtmlToText(t.Get(first, "Body (HTML)", "Body HTML")), status,
                options, variants, Photos(images.OrderBy(x => x.Position).Select(x => x.Image), title, number, warnings),
                t.Get(first, "Type") is { } type ? [type] : [],
                Fit(t.Get(first, "SEO Title"), 70), Fit(t.Get(first, "SEO Description"), 320), weights.Max()));
        }
        return new ParsedCatalog(Shopify, products, warnings);
    }

    // ---------------- WooCommerce ----------------

    private static ParsedCatalog ReadWooCommerce(CsvTable t)
    {
        var products = new List<ImportedProduct>();
        var warnings = new List<ImportIssue>();
        var rows = t.Rows.Select((row, i) => (Row: row, Number: i + 2)).ToList();
        string Type((string[] Row, int Number) r) => (t.Get(r.Row, "Type") ?? "simple").ToLowerInvariant();

        // Variations point at their parent as "id:123" or by the parent's SKU.
        var variations = rows.Where(r => Type(r).Contains("variation"))
            .GroupBy(r => (t.Get(r.Row, "Parent") ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var (row, number) in rows.Where(r => !Type(r).Contains("variation")))
        {
            var title = t.Get(row, "Name");
            var type = Type((row, number));
            if (title is null)
            {
                warnings.Add(new(number, "(no name)", "Skipped: no name."));
                continue;
            }
            if (!type.Contains("simple") && !type.Contains("variable"))
            {
                warnings.Add(new(number, title, $"Skipped: '{type}' products aren't supported (only simple and variable)."));
                continue;
            }

            var images = Split(t.Get(row, "Images")).Select(url => new ProductImageDto(url, null)).ToList();
            var options = new List<ProductOptionDto>();
            var variants = new List<VariantInput>();
            var weights = new List<int?>();

            if (type.Contains("variable"))
            {
                var children = (t.Get(row, "ID") is { } id && variations.TryGetValue("id:" + id, out var byId) ? byId : null)
                    ?? (t.Get(row, "SKU") is { } sku && variations.TryGetValue(sku, out var bySku) ? bySku : null)
                    ?? [];

                // Options: the attributes the variations actually use (at most three).
                var names = new List<string>();
                foreach (var (child, _) in children)
                    for (var i = 1; i <= 9; i++)
                        if (t.Get(child, $"Attribute {i} name") is { } name && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
                if (names.Count > 3)
                {
                    warnings.Add(new(number, title, $"Skipped: it has {names.Count} options; Flowshop allows 3."));
                    continue;
                }

                foreach (var (child, childNumber) in children)
                {
                    var values = new string?[3];
                    for (var i = 1; i <= 9; i++)
                    {
                        var index = t.Get(child, $"Attribute {i} name") is { } name ? names.FindIndex(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) : -1;
                        if (index >= 0) values[index] = Split(t.Get(child, $"Attribute {i} value(s)")).FirstOrDefault();
                    }
                    if (values.Take(names.Count).Any(v => v is null))
                    {
                        warnings.Add(new(childNumber, title, "A variation set to 'any' option was skipped: add it as specific variants after importing."));
                        continue;
                    }
                    variants.Add(WooVariant(t, child, values));
                    weights.Add(Grams(t.Get(child, "Weight (kg)"), 1000));
                    images.AddRange(Split(t.Get(child, "Images")).Select(url => new ProductImageDto(url, null)));
                }
                for (var i = 0; i < names.Count; i++)
                {
                    var values = variants.Select(v => i switch { 0 => v.Option1, 1 => v.Option2, _ => v.Option3 })
                        .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    options.Add(new ProductOptionDto(names[i], values));
                }
            }
            else
            {
                variants.Add(WooVariant(t, row, new string?[3]));
            }

            if (variants.Count == 0)
            {
                warnings.Add(new(number, title, "Skipped: no variations with a price."));
                continue;
            }
            if (variants.Any(v => v.PriceCents == 0))
                warnings.Add(new(number, title, "Some prices were missing and set to R0. Check them before publishing."));

            var collections = Split(t.Get(row, "Categories"))
                .Select(c => c.Split('>').Last().Trim())
                .Where(c => c.Length > 0 && !c.Equals("Uncategorized", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            products.Add(new ImportedProduct(number, title, null,
                HtmlToText(t.Get(row, "Description")) ?? HtmlToText(t.Get(row, "Short description")),
                t.Get(row, "Published") == "1" ? ProductStatus.Active : ProductStatus.Draft,
                options, variants, Photos(images, title, number, warnings), collections, null, null,
                weights.Max() ?? Grams(t.Get(row, "Weight (kg)"), 1000)));
        }
        return new ParsedCatalog(WooCommerce, products, warnings);
    }

    private static VariantInput WooVariant(CsvTable t, string[] row, string?[] values)
    {
        var regular = Cents(t.Get(row, "Regular price"));
        var sale = Cents(t.Get(row, "Sale price"));
        var price = sale ?? regular ?? 0;
        var stock = int.TryParse(t.Get(row, "Stock"), out var s) ? Math.Max(0, s) : (int?)null;
        var outOfStock = t.Get(row, "In stock?") == "0";
        return new VariantInput(null, values[0], values[1], values[2], price,
            sale is not null ? CompareAt(regular, price) : null,
            t.Get(row, "SKU"), stock is not null || outOfStock, stock ?? 0);
    }

    // ---------------- shared ----------------

    /// <summary>A weight in the file's unit (grams: 1, kilograms: 1000) as whole grams; null when missing or not sensible.</summary>
    public static int? Grams(string? value, int gramsPerUnit)
    {
        if (!decimal.TryParse(value?.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)) return null;
        var grams = Math.Round(amount * gramsPerUnit, MidpointRounding.AwayFromZero);
        return grams is > 0 and <= ProductService.MaxWeightGrams ? (int)grams : null;
    }

    private static List<ProductImageDto> Photos(IEnumerable<ProductImageDto> images, string title, int row, List<ImportIssue> warnings)
    {
        var unique = images
            .Where(i => Uri.TryCreate(i.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            .DistinctBy(i => i.Url)
            .Select(i => i with { Alt = Fit(i.Alt, 200) })
            .ToList();
        if (unique.Count > ProductService.MaxImages)
        {
            warnings.Add(new(row, title, $"Only the first {ProductService.MaxImages} of {unique.Count} photos will be copied."));
            unique = unique.Take(ProductService.MaxImages).ToList();
        }
        return unique;
    }

    /// <summary>"199.00", "199,00", "R 1 299.50" → cents. Null when empty or not a number.</summary>
    public static long? Cents(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Replace("R", "").Replace(" ", "").Replace(" ", "");
        s = s.Contains(',') && !s.Contains('.') ? s.Replace(',', '.') : s.Replace(",", "");
        return decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rand) && rand >= 0
            ? (long)Math.Round(rand * 100, MidpointRounding.AwayFromZero)
            : null;
    }

    private static long? CompareAt(long? compare, long price) => compare is { } c && c > price ? c : null;

    private static string? Fit(string? value, int max) => value is null ? null : value.Length <= max ? value : value[..max].TrimEnd();

    private static IEnumerable<string> Split(string? list) =>
        (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Product descriptions are plain text in Flowshop: keep the words and line breaks, drop the markup.</summary>
    public static string? HtmlToText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        var s = ScriptOrStyle().Replace(html, "");
        s = ListItem().Replace(s, "\n• ");
        s = BlockEnd().Replace(s, "\n");
        s = Tag().Replace(s, "");
        s = WebUtility.HtmlDecode(s).Replace(' ', ' ');
        var lines = s.Split('\n').Select(l => Spaces().Replace(l, " ").Trim());
        s = BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
        if (s.Length == 0) return null;
        return s.Length <= 10_000 ? s : s[..10_000];
    }

    [GeneratedRegex(@"<(script|style)\b.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptOrStyle();
    [GeneratedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItem();
    // Not </li>: each <li> already starts a new line, so ending it too would leave blank lines between bullets.
    [GeneratedRegex(@"<br\s*/?>|</(p|div|h[1-6]|tr|ul|ol)\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();
    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tag();
    [GeneratedRegex(@"[ \t\r\f\v]+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
