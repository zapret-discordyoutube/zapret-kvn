using Kvn.Services; using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// The chosen row leaves the subscription: what stands in its place (the names are those of the real subscription, 2026-12-29). The same cases as Android `VanishedRowTest`.
public class VanishedRowTests
{
    static StoredServer Row(string name) => new() { Id = name, Name = name, ProviderName = name, SubscriptionId = "sub" };
    [Fact]
    public void The_same_line_then_the_same_exit_then_the_same_country()
    {
        var sub = new StoredSubscription { Id = "sub", Service = true, ServerIds = new() { ["🇫🇮 Finovenus · Timentry"] = new("timentry", "vless", "finovenus"), ["🇳🇱 Nlearth · Tiraven"] = new("tiraven", "vless", "nlearth"), ["🇳🇱 Serln · Tiraven"] = new("tiraven", "vless", "serln"), ["🇳🇱 Hipnil · Rumax"] = new("rumax", "vless", "hipnil") } };
        var gone = Row("🇳🇱 Serln · Tiraven ws"); var line = new ServerRef("tiraven", "vless", "serln"); var all = sub.ServerIds.Keys.Select(Row).ToList(); string? Take(ServerRef? l, params string[] without) => Library.InPlaceOf(gone, l, all.Where(s => !without.Contains(s.Name)).ToList(), sub, new[] { sub })?.Name;
        Assert.Equal("🇳🇱 Serln · Tiraven", Take(line)); Assert.Equal("🇳🇱 Nlearth · Tiraven", Take(line, "🇳🇱 Serln · Tiraven")); Assert.Equal("🇳🇱 Hipnil · Rumax", Take(line, "🇳🇱 Serln · Tiraven", "🇳🇱 Nlearth · Tiraven")); Assert.Null(Take(line, "🇳🇱 Serln · Tiraven", "🇳🇱 Nlearth · Tiraven", "🇳🇱 Hipnil · Rumax"));
        Assert.StartsWith("🇳🇱", Take(null)); sub.LineNotes["🇳🇱 Serln · Tiraven"] = new(true, "", ""); Assert.Equal("🇳🇱 Nlearth · Tiraven", Take(line));
    }
}
