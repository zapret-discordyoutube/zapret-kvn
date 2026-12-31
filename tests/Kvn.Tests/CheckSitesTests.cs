using Kvn.Cores;
using Xunit;
namespace Kvn.Tests;

/// The sites a line is checked by (owner 2026-12-31 «надо через несколько запасные»), the header agreed with the service the same day; the same cases as Android `CheckSitesTest`.
public class CheckSitesTests
{
    const string Agreed = "https://cp.cloudflare.com/generate_204,https://www.gstatic.com/generate_204,https://captive.apple.com/hotspot-detect.html,https://connectivity-check.ubuntu.com/";

    [Fact]
    public void The_agreed_list_is_the_built_in_one_and_another_takes_its_place()
    {
        Assert.Equal(CheckSites.BuiltIn, CheckSites.Parse(Agreed)); Assert.Equal(4, CheckSites.BuiltIn.Select(s => new Uri(s).Host).Distinct().Count()); Assert.All(CheckSites.Asked, s => Assert.StartsWith("http://", s));
        Assert.Equal(new[] { "https://a.example.com/x", "https://b.example.org/", "https://c.example.net/y" }, CheckSites.Parse("https://a.example.com/x, https://b.example.org/ ,https://c.example.net/y,https://A.example.com/again"));
        Assert.Equal(6, CheckSites.Parse(string.Join(',', Enumerable.Range(1, 9).Select(i => $"https://s{i}.example.com/"))).Count);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("https://one.example.com/,https://two.example.com/")] [InlineData("http://a.example.com/,http://b.example.com/,http://c.example.com/")]
    [InlineData("https://user:pass@a.example.com/,https://10.0.0.1/,https://c.example.com:8443/,https://localhost/")]
    public void A_spoilt_or_short_list_is_not_taken(string? value) => Assert.Same(CheckSites.BuiltIn, CheckSites.Parse(value));

    [Fact]
    public void All_but_one_must_say_nothing() { Assert.Equal(3, Kvn.Outage.SickExit.SilentOf(4)); Assert.Equal(2, Kvn.Outage.SickExit.SilentOf(3)); Assert.Equal(5, Kvn.Outage.SickExit.SilentOf(6)); }
}
