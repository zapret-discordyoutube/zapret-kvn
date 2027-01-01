using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The pick of a server over the life of the program and its update. The same cases as Android `EntryPicksTest`.
public class EntryPicksTests
{
    static FoldLine L(string id, string name, string entry, string way) => new(id, name, "ours", $"n1.{entry}.lines.example", way, true);
    static readonly FoldServer Serln = ServerFold.Of(new[] { L("s1", "🇳🇱 Serln · Tiraven", "tiraven", "gRPC"), L("s2", "🇳🇱 Serln · Tiraven · 2", "tiraven", "WebSocket"), L("s3", "🇳🇱 Serln · Rumax", "rumax", "gRPC") })[0];
    static string Temp() => Path.Combine(Path.GetTempPath(), "kvn-picks-" + Guid.NewGuid().ToString("N")[..8] + ".json");

    [Fact]
    public void After_the_update_the_line_chosen_before_is_picked_by_hand_and_another_server_is_automatic()
    {
        var picks = new EntryPicks(Temp()); Assert.Equal(new EntryPick("tiraven", "WebSocket", "s2"), picks.Of(Serln, "s2")); Assert.Equal(EntryPick.Automatic, picks.Of(Serln, "a line of another server"));
        picks.Worked(Serln, "s2"); Assert.True(picks.Of(Serln, "s2").ByHand); Assert.Equal("s2", picks.LastOf(Serln));   // a connect is not a pick
    }

    [Fact]
    public void A_pick_and_the_return_to_automatic_outlive_the_program()
    {
        var file = Temp(); var picks = new EntryPicks(file); picks.Pick(Serln, new("rumax")); picks.Worked(Serln, "s3"); Assert.Equal(new EntryPick("rumax"), new EntryPicks(file).Of(Serln, "s2")); Assert.Equal("s3", new EntryPicks(file).LastOf(Serln));
        picks.Pick(Serln, EntryPick.Automatic); Assert.Equal(EntryPick.Automatic, new EntryPicks(file).Of(Serln, "s3"));   // said once, the chosen line of the moment does not turn it into a pick by hand
        File.WriteAllText(file, "{broken"); Assert.Equal("s1", new EntryPicks(file).Of(Serln, "s1").Line);
    }
}
