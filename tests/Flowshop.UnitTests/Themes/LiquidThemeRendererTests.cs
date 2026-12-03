using Flowshop.Modules.Themes;
using Microsoft.Extensions.Options;

namespace Flowshop.UnitTests.Themes;

public class LiquidThemeRendererTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("themes-").FullName;
    private static readonly ShopDrop Shop = new("Demo Boutique", "http://demo.shops.localhost", "ZAR");

    private LiquidThemeRenderer Renderer(string root, int maxSteps = 100_000) =>
        new(Options.Create(new ThemeOptions { ThemesRoot = root, MaxSteps = maxSteps }));

    private void WriteTheme(string name, string layout, string template, string templateName = "index")
    {
        Directory.CreateDirectory(Path.Combine(_root, name, "layout"));
        Directory.CreateDirectory(Path.Combine(_root, name, "templates"));
        File.WriteAllText(Path.Combine(_root, name, "layout", "theme.liquid"), layout);
        File.WriteAllText(Path.Combine(_root, name, "templates", templateName + ".liquid"), template);
    }

    [Fact]
    public async Task Renders_the_real_starter_theme()
    {
        var products = new List<ProductDrop>
        {
            new("Shweshwe Wrap Dress", "shweshwe-wrap-dress", "/products/shweshwe-wrap-dress", null, 89_900, 120_000, null),
        };

        var html = await Renderer(FindRepoThemes()).RenderAsync("starter",
            new StorefrontPage("index", Shop, "Demo Boutique", Products: products));

        Assert.Contains("<title>Demo Boutique</title>", html);
        Assert.Contains("Shweshwe Wrap Dress", html);
        Assert.Contains("R899.00", html);
        Assert.Contains("<s>R1,200.00</s>", html);
        Assert.Contains("/assets/theme.css", html);
    }

    [Fact]
    public async Task Layout_wraps_template_and_template_output_is_html_encoded()
    {
        WriteTheme("t1", "<main>{{ content_for_layout }}</main>", "<h1>{{ shop.name }}</h1>");
        var html = await Renderer(_root).RenderAsync("t1",
            new StorefrontPage("index", Shop with { Name = "<script>x</script>" }, "x"));

        Assert.StartsWith("<main><h1>", html);
        Assert.DoesNotContain("<script>", html);
    }

    [Fact]
    public async Task Themes_can_only_read_allow_listed_members()
    {
        // 'Equals' and 'EqualityContract' exist on the record but are not registered.
        WriteTheme("t2", "{{ content_for_layout }}", "[{{ shop.EqualityContract }}][{{ shop.currency }}]");
        var html = await Renderer(_root).RenderAsync("t2", new StorefrontPage("index", Shop, "x"));
        Assert.Equal("[][ZAR]", html);
    }

    [Fact]
    public async Task Runaway_loops_are_stopped()
    {
        WriteTheme("t3", "{{ content_for_layout }}",
            "{% for a in (1..1000) %}{% for b in (1..1000) %}x{% endfor %}{% endfor %}");
        await Assert.ThrowsAnyAsync<Exception>(() =>
            Renderer(_root, maxSteps: 10_000).RenderAsync("t3", new StorefrontPage("index", Shop, "x")));
    }

    [Theory]
    [InlineData("../etc")]
    [InlineData("Starter")]
    [InlineData("a/b")]
    public void Rejects_unsafe_theme_names(string name) =>
        Assert.Throws<ThemeRenderException>(() => Renderer(_root).ThemeDirectory(name));

    [Fact]
    public async Task Reports_missing_theme_files()
    {
        var error = await Assert.ThrowsAsync<ThemeRenderException>(() =>
            Renderer(_root).RenderAsync("nothere", new StorefrontPage("index", Shop, "x")));
        Assert.Contains("missing", error.Message);
    }

    [Theory]
    [InlineData(0, "R0.00")]
    [InlineData(6_500, "R65.00")]
    [InlineData(123_456_789, "R1,234,567.89")]
    public void Formats_rand(long cents, string expected) => Assert.Equal(expected, LiquidThemeRenderer.FormatMoney(cents));

    private static string FindRepoThemes()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "themes");
            if (Directory.Exists(Path.Combine(candidate, "starter"))) return candidate;
        }
        throw new DirectoryNotFoundException("Could not find the repo's themes folder.");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
