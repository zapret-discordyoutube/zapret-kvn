using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The folding of the list. The names have the shapes of the real subscription of 2027-01-01 (571 VLESS rows, 23 servers), the hosts keep only the part the program reads. The same cases as Android `ServerFoldTest`.
public class ServerFoldTests
{
    static FoldLine L(string id, string name, string entry, string way, string sub = "ours", bool ours = true) => new(id, name, sub, $"n1.{entry}.lines.example", way, ours);
    static readonly FoldLine[] List =
    {
        L("s1", "🇳🇱 Serln · Tiraven", "tiraven", "gRPC"), L("s2", "🇳🇱 Serln · Tiraven · 2", "tiraven", "WebSocket"), L("s3", "🇳🇱 Serln · Rumax", "rumax", "gRPC"), L("s4", "🇳🇱 Serln · Rumax · 2", "rumax", "WebSocket"),
        L("r1", "🇷🇺 Rusina", "rusina", "gRPC"), L("r2", "🇷🇺 Rusina · 2", "rusina", "WebSocket"), L("r3", "🇷🇺 Rusina · 11", "rusina", "gRPC"),
        L("v1", "🇳🇱 Serln через Россию", "tiraven", "gRPC"), L("n1", "🇳🇱 Serln · Tiraven", "tiraven", "NaiveProxy", sub: "naive"),
        L("f1", "🇳🇱 Serln · Tiraven", "tiraven", "gRPC", sub: "foreign", ours: false), L("f2", "🇳🇱 Serln · Rumax", "rumax", "gRPC", sub: "foreign", ours: false),
    };

    [Fact]
    public void A_server_is_one_row_with_its_entries_inside()
    {
        var rows = ServerFold.Of(List); Assert.Equal(new[] { "🇳🇱 Serln", "🇷🇺 Rusina", "🇳🇱 Serln через Россию", "🇳🇱 Serln", "🇳🇱 Serln · Tiraven", "🇳🇱 Serln · Rumax" }, rows.Select(r => r.Title));
        Assert.Equal(new[] { "Tiraven", "Rumax" }, rows[0].Entries.Select(e => e.Title)); Assert.All(rows[0].Entries, e => Assert.Equal(new[] { "WebSocket", "gRPC" }, e.Ways));
        Assert.Equal("Rusina", Assert.Single(rows[1].Entries).Title); Assert.Equal(3, rows[1].Lines.Count()); Assert.True(rows[1].HasChoice);   // numbered lines are one entry with two ways
        Assert.All(rows.Skip(2), r => Assert.False(r.HasChoice)); Assert.Equal(List.Select(l => l.Id).Order(), rows.SelectMany(r => r.Lines).Select(l => l.Id).Order());   // nothing is lost, nothing twice
    }

    [Fact]
    public void A_pick_leaves_only_its_lines_and_a_dead_pick_leaves_all()
    {
        var serln = ServerFold.Of(List)[0]; string[] Ids(EntryPick p) => ServerFold.Open(serln, p).Select(l => l.Id).ToArray();
        Assert.Equal(new[] { "s1", "s2", "s3", "s4" }, Ids(EntryPick.Automatic)); Assert.Equal(new[] { "s3", "s4" }, Ids(new("rumax"))); Assert.Equal(new[] { "s4" }, Ids(new("rumax", "WebSocket"))); Assert.Equal(new[] { "s1", "s3" }, Ids(new("", "gRPC")));
        Assert.Equal(new[] { "s1", "s2", "s3", "s4" }, Ids(new("gone"))); Assert.Equal(new[] { "s1", "s2" }, Ids(new("tiraven", "XHTTP"))); Assert.Equal(new[] { "s2" }, Ids(new("tiraven", "WebSocket", "s2"))); Assert.Equal(new[] { "s2" }, Ids(new("tiraven", "WebSocket", "removed")));
    }

    /// Who had a line chosen keeps this very line, for every line of the list.
    [Fact]
    public void The_line_chosen_before_stays_chosen()
    {
        foreach (var server in ServerFold.Of(List)) foreach (var line in server.Lines) { var pick = ServerFold.KeepLine(server, line.Id); Assert.Equal(server.HasChoice, pick.ByHand); Assert.Equal(line.Id, server.HasChoice ? Assert.Single(ServerFold.Open(server, pick)).Id : server.Lines.Single().Id); }
    }
}
