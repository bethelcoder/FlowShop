using Flowshop.Modules.Tenancy.Application;

namespace Flowshop.UnitTests.Tenancy;

public class SubdomainAndHostTests
{
    [Theory]
    [InlineData("acme")]
    [InlineData("mama-s-kitchen")]
    [InlineData("shop2026")]
    public void Accepts_valid_subdomains(string value) => Assert.Null(SubdomainRules.Validate(value));

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("-acme")]
    [InlineData("acme-")]
    [InlineData("ac--me")]
    [InlineData("acme.shop")]
    [InlineData("admin")]
    [InlineData("domains")]
    [InlineData("WWW")]
    public void Rejects_invalid_or_reserved_subdomains(string value) => Assert.NotNull(SubdomainRules.Validate(value));

    [Theory]
    [InlineData("Acme.Shops.Localhost:5200", "acme.shops.localhost")]
    [InlineData("acme.shops.localhost.", "acme.shops.localhost")]
    [InlineData("[::1]:5200", "[::1]")]
    public void Normalizes_hosts(string host, string expected) => Assert.Equal(expected, HostParser.Normalize(host));

    [Theory]
    [InlineData("acme.shops.localhost", "acme")]
    [InlineData("shops.localhost", null)]
    [InlineData("a.b.shops.localhost", null)]
    [InlineData("shop.acme.co.za", null)]
    [InlineData("evilshops.localhost", null)]
    public void Extracts_store_subdomain(string host, string? expected) =>
        Assert.Equal(expected, HostParser.GetSubdomain(host, "shops.localhost"));
}
