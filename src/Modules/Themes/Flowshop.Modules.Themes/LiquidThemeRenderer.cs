using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Fluid;
using Fluid.Values;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Themes;

public sealed class ThemeOptions
{
    /// <summary>Folder holding one sub-folder per theme (layout/, templates/, snippets/, assets/).</summary>
    public string ThemesRoot { get; set; } = "themes";
    /// <summary>Stops runaway loops in a theme. Each tag/output counts as a step.</summary>
    public int MaxSteps { get; set; } = 100_000;
    public int MaxRecursion { get; set; } = 32;
}

public sealed class ThemeRenderException(string message) : Exception(message);

/// <summary>
/// Renders Shopify-style themes with Fluid: the page template first, then layout/theme.liquid
/// with the result passed in as <c>content_for_layout</c>. Parsed templates are cached and
/// re-parsed only when the file changes. All output is HTML-encoded (Fluid does not encode by default).
/// </summary>
public sealed partial class LiquidThemeRenderer(IOptions<ThemeOptions> options)
{
    private static readonly FluidParser Parser = new();
    private readonly ConcurrentDictionary<string, TemplateOptions> _optionsByTheme = new();
    private readonly ConcurrentDictionary<string, (DateTime Modified, IFluidTemplate Template)> _templates = new();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
    private static partial Regex SafeName();

    public string ThemeDirectory(string themeName)
    {
        if (!SafeName().IsMatch(themeName)) throw new ThemeRenderException($"Invalid theme name '{themeName}'.");
        return Path.GetFullPath(Path.Combine(options.Value.ThemesRoot, themeName));
    }

    public async Task<string> RenderAsync(string themeName, StorefrontPage page)
    {
        if (!SafeName().IsMatch(page.Template)) throw new ThemeRenderException($"Invalid template name '{page.Template}'.");

        var themeDir = ThemeDirectory(themeName);
        var templateOptions = _optionsByTheme.GetOrAdd(themeDir, CreateOptions);

        var context = CreateContext(page, templateOptions);
        var body = await GetTemplate(Path.Combine(themeDir, "templates", page.Template + ".liquid")).RenderAsync(context, HtmlEncoder.Default);

        var layoutContext = CreateContext(page, templateOptions);
        layoutContext.SetValue("content_for_layout", StringValue.Create(body, false));
        return await GetTemplate(Path.Combine(themeDir, "layout", "theme.liquid")).RenderAsync(layoutContext, HtmlEncoder.Default);
    }

    private TemplateContext CreateContext(StorefrontPage page, TemplateOptions templateOptions)
    {
        var context = new TemplateContext(templateOptions);
        context.SetValue("shop", page.Shop);
        context.SetValue("page_title", page.PageTitle);
        context.SetValue("template", page.Template);
        if (page.Products is not null) context.SetValue("products", page.Products);
        if (page.Product is not null) context.SetValue("product", page.Product);
        context.SetValue("collections", page.Collections ?? []);
        if (page.Collection is not null) context.SetValue("collection", page.Collection);
        if (page.Paginate is not null) context.SetValue("paginate", page.Paginate);
        if (page.Search is not null) context.SetValue("search", page.Search);
        if (page.Cart is not null) context.SetValue("cart", page.Cart);
        // Theme settings: {{ settings.accent_color }}, {% if settings.show_vat_note %} ...
        context.SetValue("settings", page.Settings ?? new Dictionary<string, object>());
        return context;
    }

    private IFluidTemplate GetTemplate(string path)
    {
        if (!File.Exists(path)) throw new ThemeRenderException($"Theme file missing: {Path.GetFileName(path)}");
        var modified = File.GetLastWriteTimeUtc(path);

        if (_templates.TryGetValue(path, out var cached) && cached.Modified == modified) return cached.Template;

        if (!Parser.TryParse(File.ReadAllText(path), out var template, out var error))
            throw new ThemeRenderException($"Liquid error in {Path.GetFileName(path)}: {error}");

        _templates[path] = (modified, template);
        return template;
    }

    private TemplateOptions CreateOptions(string themeDir)
    {
        var builder = new TemplateOptionsBuilder()
            .WithMaxSteps(options.Value.MaxSteps)
            .WithMaxRecursion(options.Value.MaxRecursion)
            .WithCultureInfo(CultureInfo.InvariantCulture)
            .ConfigureMemberAccess(RegisterDrops)
            .AddFilter("money", MoneyFilter)
            .AddFilter("asset_url", AssetUrlFilter);

        var snippets = Path.Combine(themeDir, "snippets");
        if (Directory.Exists(snippets))
            builder.WithFileProvider(new FileProviderTemplateFileProvider(new PhysicalFileProvider(snippets)));

        return builder.Build();
    }

    /// <summary>
    /// Allow-list of what themes can read, using Shopify-style snake_case names.
    /// Anything not registered here renders as empty.
    /// </summary>
    private static void RegisterDrops(MemberAccessStrategy s)
    {
        s.Register<ShopDrop, string>("name", x => x.Name);
        s.Register<ShopDrop, string>("url", x => x.Url);
        s.Register<ShopDrop, string>("currency", x => x.Currency);

        s.Register<ProductDrop, string>("title", x => x.Title);
        s.Register<ProductDrop, string>("handle", x => x.Handle);
        s.Register<ProductDrop, string>("url", x => x.Url);
        s.Register<ProductDrop, string?>("description", x => x.Description);
        s.Register<ProductDrop, long>("price", x => x.Price);
        s.Register<ProductDrop, long?>("compare_at_price", x => x.CompareAtPrice);
        s.Register<ProductDrop, string?>("featured_image", x => x.FeaturedImage);
        s.Register<ProductDrop, bool>("on_sale", x => x.OnSale);
        s.Register<ProductDrop, bool>("available", x => x.Available);
        s.Register<ProductDrop, bool>("has_only_default_variant", x => x.HasOnlyDefaultVariant);
        s.Register<ProductDrop, bool>("price_varies", x => x.PriceVaries);
        s.Register<ProductDrop, IReadOnlyList<ImageDrop>>("images", x => x.Images ?? []);
        s.Register<ProductDrop, IReadOnlyList<OptionDrop>>("options", x => x.Options ?? []);
        s.Register<ProductDrop, IReadOnlyList<VariantDrop>>("variants", x => x.Variants ?? []);
        s.Register<ProductDrop, VariantDrop?>("selected_or_first_available_variant",
            x => x.SelectedVariant ?? x.Variants?.FirstOrDefault(v => v.Available) ?? x.Variants?.FirstOrDefault());

        s.Register<ImageDrop, string>("src", x => x.Src);
        s.Register<ImageDrop, string?>("alt", x => x.Alt);

        s.Register<OptionDrop, string>("name", x => x.Name);
        s.Register<OptionDrop, int>("position", x => x.Position);
        s.Register<OptionDrop, IReadOnlyList<string>>("values", x => x.Values);

        s.Register<VariantDrop, string>("id", x => x.Id);
        s.Register<VariantDrop, string>("title", x => x.Title);
        s.Register<VariantDrop, string?>("option1", x => x.Option1);
        s.Register<VariantDrop, string?>("option2", x => x.Option2);
        s.Register<VariantDrop, string?>("option3", x => x.Option3);
        s.Register<VariantDrop, long>("price", x => x.Price);
        s.Register<VariantDrop, long?>("compare_at_price", x => x.CompareAtPrice);
        s.Register<VariantDrop, bool>("available", x => x.Available);
        s.Register<VariantDrop, string?>("sku", x => x.Sku);

        s.Register<CollectionDrop, string>("title", x => x.Title);
        s.Register<CollectionDrop, string>("handle", x => x.Handle);
        s.Register<CollectionDrop, string>("url", x => x.Url);
        s.Register<CollectionDrop, string?>("description", x => x.Description);
        s.Register<CollectionDrop, string?>("image", x => x.Image);
        s.Register<CollectionDrop, int>("products_count", x => x.ProductsCount);

        s.Register<PaginateDrop, int>("current_page", x => x.CurrentPage);
        s.Register<PaginateDrop, int>("pages", x => x.Pages);
        s.Register<PaginateDrop, int>("items", x => x.Items);
        s.Register<PaginateDrop, string?>("previous_url", x => x.PreviousUrl);
        s.Register<PaginateDrop, string?>("next_url", x => x.NextUrl);

        s.Register<SearchDrop, string>("terms", x => x.Terms);
        s.Register<SearchDrop, bool>("performed", x => x.Performed);
        s.Register<SearchDrop, IReadOnlyList<ProductDrop>>("results", x => x.Results);
        s.Register<SearchDrop, int>("results_count", x => x.Results.Count);

        s.Register<CartDrop, int>("item_count", x => x.ItemCount);
        s.Register<CartDrop, long>("total_price", x => x.TotalPrice);
        s.Register<CartDrop, IReadOnlyList<CartItemDrop>>("items", x => x.Items);
        s.Register<CartDrop, IReadOnlyList<string>>("messages", x => x.Messages);

        s.Register<CartItemDrop, string>("variant_id", x => x.VariantId);
        s.Register<CartItemDrop, string>("product_title", x => x.ProductTitle);
        s.Register<CartItemDrop, string>("variant_title", x => x.VariantTitle);
        s.Register<CartItemDrop, string>("url", x => x.Url);
        s.Register<CartItemDrop, string?>("image", x => x.Image);
        s.Register<CartItemDrop, int>("quantity", x => x.Quantity);
        s.Register<CartItemDrop, long>("price", x => x.Price);
        s.Register<CartItemDrop, long>("line_price", x => x.LinePrice);
        s.Register<CartItemDrop, bool>("available", x => x.Available);
    }

    /// <summary>{{ product.price | money }} → R1,299.00 (prices are stored in cents).</summary>
    public static string FormatMoney(decimal cents) =>
        "R" + (cents / 100m).ToString("#,##0.00", CultureInfo.InvariantCulture);

    private static ValueTask<FluidValue> MoneyFilter(FluidValue input, FilterArguments arguments, TemplateContext context) =>
        new(StringValue.Create(FormatMoney(input.ToNumberValue(context))));

    private static ValueTask<FluidValue> AssetUrlFilter(FluidValue input, FilterArguments arguments, TemplateContext context) =>
        new(StringValue.Create("/assets/" + Uri.EscapeDataString(input.ToStringValue(context))));
}
