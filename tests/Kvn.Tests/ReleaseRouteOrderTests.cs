using Kvn.Services.Updates;
using Xunit;

namespace Kvn.Tests;

public class ReleaseRouteOrderTests
{
    static readonly TimeSpan Never = TimeSpan.FromDays(1);

    [Fact]
    public void With_the_VPN_up_the_update_goes_through_it_first_then_straight_then_the_bypass() =>
        Assert.Equal(new[] { "через VPN", "напрямую", "в обход блокировки" }, ReleaseRoutes.Order(true, "", Never));

    [Fact]
    public void Without_a_VPN_it_is_straight_then_the_bypass() =>
        Assert.Equal(new[] { "напрямую", "в обход блокировки" }, ReleaseRoutes.Order(false, "", Never));

    [Fact]
    public void The_route_that_worked_last_moves_up_among_the_non_VPN_routes_for_half_an_hour_and_never_displaces_the_VPN()
    {
        Assert.Equal(new[] { "в обход блокировки", "напрямую" }, ReleaseRoutes.Order(false, "в обход блокировки", TimeSpan.FromMinutes(5)));   // a blocked host is not asked straight again for every file
        Assert.Equal(new[] { "через VPN", "в обход блокировки", "напрямую" }, ReleaseRoutes.Order(true, "в обход блокировки", TimeSpan.FromMinutes(5)));
        Assert.Equal(new[] { "через VPN", "напрямую", "в обход блокировки" }, ReleaseRoutes.Order(true, "напрямую", TimeSpan.FromMinutes(5)));   // straight worked when the VPN was off: the VPN is still first now
        Assert.Equal(new[] { "через VPN", "напрямую", "в обход блокировки" }, ReleaseRoutes.Order(true, "в обход блокировки", TimeSpan.FromMinutes(45)));   // the memory is half an hour
    }
}
