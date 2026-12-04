using System.Reflection;
using NetArchTest.Rules;

namespace Flowshop.Architecture.Tests;

/// <summary>
/// Modules must not reach into each other. Hosts compose them; modules talk only through
/// their own Contracts (and later, through events).
/// </summary>
public class ModuleBoundaryTests
{
    private static readonly Dictionary<string, Assembly> Modules = new()
    {
        ["Flowshop.Modules.Tenancy"] = typeof(Flowshop.Modules.Tenancy.TenancyModule).Assembly,
        ["Flowshop.Modules.Catalog"] = typeof(Flowshop.Modules.Catalog.CatalogModule).Assembly,
        ["Flowshop.Modules.Themes"] = typeof(Flowshop.Modules.Themes.ThemesModule).Assembly,
        ["Flowshop.Modules.Identity"] = typeof(Flowshop.Modules.Identity.IdentityModule).Assembly,
        ["Flowshop.Modules.Payments"] = typeof(Flowshop.Modules.Payments.PaymentsModule).Assembly,
        ["Flowshop.Modules.Shipping"] = typeof(Flowshop.Modules.Shipping.ShippingModule).Assembly,
        ["Flowshop.Modules.Notifications"] = typeof(Flowshop.Modules.Notifications.NotificationsModule).Assembly,
        ["Flowshop.Modules.Orders"] = typeof(Flowshop.Modules.Orders.OrdersModule).Assembly,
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
        var result = Types.InAssembly(Modules["Flowshop.Modules.Themes"])
            .ShouldNot().HaveDependencyOnAny("Microsoft.EntityFrameworkCore", "Npgsql").GetResult();
        Assert.True(result.IsSuccessful);
    }
}
