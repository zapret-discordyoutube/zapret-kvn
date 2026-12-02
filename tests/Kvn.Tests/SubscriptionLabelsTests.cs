using Kvn.Services.Subscriptions;
using Xunit;

namespace Kvn.Tests;

public class SubscriptionLabelsTests
{
    [Fact]
    public void The_owners_four_subscriptions_stay_four_folders()
    {   // the real names of his library on 2026-12-02: two of each, which showed as two folders of 90 and 1482
        var shown = SubscriptionLabels.Unique(new[] { ("a", "vpnbot-hysteria2"), ("b", "vpnbot-xray"), ("c", "vpnbot-hysteria2"), ("d", "vpnbot-xray") });
        Assert.Equal(4, shown.Values.Distinct().Count());
        Assert.Equal("vpnbot-hysteria2", shown["a"]); Assert.Equal("vpnbot-xray", shown["b"]);
        Assert.Equal("vpnbot-hysteria2 (2)", shown["c"]); Assert.Equal("vpnbot-xray (2)", shown["d"]);
    }

    [Fact]
    public void A_suffix_never_lands_on_another_subscriptions_own_name_and_the_order_is_stable()
    {
        var shown = SubscriptionLabels.Unique(new[] { ("a", "Work"), ("b", "Work"), ("c", "Work (2)") });
        Assert.Equal(3, shown.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("Work", shown["a"]); Assert.Equal("Work (2)", shown["c"]); Assert.Equal("Work (3)", shown["b"]);
        Assert.Equal(shown, SubscriptionLabels.Unique(new[] { ("a", "Work"), ("b", "Work"), ("c", "Work (2)") }));   // the same library gives the same labels
    }

    [Fact]
    public void Case_and_blanks_do_not_make_two_names_different() =>
        Assert.Equal(2, SubscriptionLabels.Unique(new[] { ("a", "Моя "), ("b", "моя") }).Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());

    [Fact]
    public void Unique_names_are_left_alone() =>
        Assert.Equal(new[] { "A", "B" }, SubscriptionLabels.Unique(new[] { ("1", "A"), ("2", "B") }).Values.ToArray());
}
