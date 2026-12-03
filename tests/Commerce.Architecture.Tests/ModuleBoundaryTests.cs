using System.Reflection;
using NetArchTest.Rules;

namespace Commerce.Architecture.Tests;

/// <summary>
/// Modules must not reach into each other. Hosts compose them; modules talk only through
/// their own Contracts (and later, through events).
/// </summary>
public class ModuleBoundaryTests
{
    private static readonly Dictionary<string, Assembly> Modules = new()
    {
        ["Commerce.Modules.Tenancy"] = typeof(Commerce.Modules.Tenancy.TenancyModule).Assembly,
        ["Commerce.Modules.Catalog"] = typeof(Commerce.Modules.Catalog.CatalogModule).Assembly,
        ["Commerce.Modules.Themes"] = typeof(Commerce.Modules.Themes.ThemesModule).Assembly,
    };

    public static TheoryData<string, string> Pairs()
    {
        var data = new TheoryData<string, string>();
        foreach (var from in Modules.Keys)
            foreach (var to in Modules.Keys.Where(k => k != from))
                data.Add(from, to);
        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Modules_do_not_depend_on_each_other(string module, string otherModule)
    {
        var result = Types.InAssembly(Modules[module]).ShouldNot().HaveDependencyOn(otherModule).GetResult();
        Assert.True(result.IsSuccessful,
            $"{module} depends on {otherModule}: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Themes_never_see_persistence()
    {
        var result = Types.InAssembly(Modules["Commerce.Modules.Themes"])
            .ShouldNot().HaveDependencyOnAny("Microsoft.EntityFrameworkCore", "Npgsql").GetResult();
        Assert.True(result.IsSuccessful);
    }
}
