using Flowshop.Modules.Themes;
using Microsoft.Extensions.Options;

namespace Flowshop.UnitTests.Themes;

public class ThemeCatalogTests
{
    private static readonly string Root = FindRepoThemes();
    private readonly ThemeCatalog _catalog = new(Options.Create(new ThemeOptions { ThemesRoot = Root }));
    private static bool OwnStorage(string url) => url.StartsWith("https://media.flowshop.test/", StringComparison.Ordinal);

    [Fact]
    public void Lists_the_shipped_themes_with_their_settings()
    {
        var ids = _catalog.List().Select(t => t.Id).ToList();
        Assert.Contains("starter", ids);
        Assert.Contains("boutique", ids);
        Assert.Null(_catalog.Find("../secrets"));
        Assert.Null(_catalog.Find("nope"));
    }

    [Fact]
    public void Missing_values_get_defaults_and_unknown_keys_are_dropped()
    {
        var result = _catalog.Validate(_catalog.Find("boutique")!, new Dictionary<string, string?> { ["evil"] = "x", ["accent_color"] = "#ABCDEF" }, OwnStorage);
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal("#abcdef", result.Values["accent_color"]);
        Assert.Equal("cream", result.Values["background"]);
        Assert.False(result.Values.ContainsKey("evil"));
    }

    [Theory]
    [InlineData("accent_color", "red;}body{display:none")]
    [InlineData("accent_color", "#12345")]
    [InlineData("background", "neon")]
    [InlineData("logo", "https://tracker.example/logo.png")]
    [InlineData("logo", "javascript:alert(1)")]
    [InlineData("instagram", "@bad name")]
    [InlineData("show_vat_note", "yes")]
    public void Rejects_values_that_could_break_or_abuse_the_page(string setting, string value)
    {
        var result = _catalog.Validate(_catalog.Find("boutique")!, new Dictionary<string, string?> { [setting] = value }, OwnStorage);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void Text_longer_than_allowed_is_rejected()
    {
        var result = _catalog.Validate(_catalog.Find("boutique")!, new Dictionary<string, string?> { ["announcement"] = new string('x', 121) }, OwnStorage);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void Our_own_uploaded_images_are_accepted()
    {
        var result = _catalog.Validate(_catalog.Find("boutique")!,
            new Dictionary<string, string?> { ["logo"] = "https://media.flowshop.test/stores/abc/images/logo.png" }, OwnStorage);
        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task Checkbox_settings_reach_Liquid_as_real_booleans(string stored, bool shown)
    {
        // A string "false" would be truthy in Liquid; ToLiquid must turn it into a boolean.
        var settings = _catalog.ToLiquid("boutique", new Dictionary<string, string> { ["show_vat_note"] = stored, ["announcement"] = "<b>Sale</b>" });
        var renderer = new LiquidThemeRenderer(Options.Create(new ThemeOptions { ThemesRoot = Root }));

        var html = await renderer.RenderAsync("boutique", new StorefrontPage("index",
            new ShopDrop("Naledi Atelier", "http://naledi.shops.localhost", "ZAR"), "Naledi Atelier", Settings: settings));

        Assert.Equal(shown, html.Contains("VAT included"));
        Assert.Contains("&lt;b&gt;Sale&lt;/b&gt;", html);                // merchant text is encoded
        Assert.Contains("New season, made in South Africa", html);        // default for a missing value
    }

    private static string FindRepoThemes()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "themes");
            if (Directory.Exists(Path.Combine(candidate, "boutique"))) return candidate;
        }
        throw new DirectoryNotFoundException("Could not find the repo's themes folder.");
    }
}
