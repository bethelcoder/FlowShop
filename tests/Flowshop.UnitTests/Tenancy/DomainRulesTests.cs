using Flowshop.Modules.Tenancy.Application;

namespace Flowshop.UnitTests.Tenancy;

public class DomainRulesTests
{
    [Theory]
    [InlineData("www.MamasKitchen.co.za", "www.mamaskitchen.co.za")]
    [InlineData("https://shop.example.com/products?x=1", "shop.example.com")]
    [InlineData("example.com.", "example.com")]
    [InlineData("bücher.de", "xn--bcher-kva.de")]
    public void Accepts_and_tidies_domain_names(string input, string expected) =>
        Assert.Equal(expected, DomainService.Normalize(input, "myflowshop.co.za").Hostname);

    [Theory]
    [InlineData("")]
    [InlineData("localhost")]
    [InlineData("10.0.0.1")]
    [InlineData("shop.example.com:443")]
    [InlineData("-bad-.example.com")]
    [InlineData("under_score.example.com")]
    [InlineData("myflowshop.co.za")]
    [InlineData("acme.myflowshop.co.za")]
    public void Refuses_what_isnt_a_merchant_domain(string input) =>
        Assert.NotNull(DomainService.Normalize(input, "myflowshop.co.za").Error);

    [Theory]
    [InlineData("mamaskitchen.co.za", true)]
    [InlineData("www.mamaskitchen.co.za", false)]
    [InlineData("example.com", true)]
    [InlineData("shop.example.com", false)]
    public void Knows_bare_domains_need_a_records(string hostname, bool bare) =>
        Assert.Equal(bare, DomainService.IsBareDomain(hostname));
}
