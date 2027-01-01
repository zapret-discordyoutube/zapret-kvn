namespace Kvn.Services;

/// A line of our service as the list knows it: `Host` the address it dials, `Way` how («gRPC», «WebSocket», «NaiveProxy»…), `Ours` = it stands in `zapret-server-ids` (rows of other subscriptions are never folded).
public sealed record FoldLine(string Id, string Name, string Subscription, string Host, string Way, bool Ours);

/// One entry of a server: the name people read, its ways, its lines. An entry may have several lines of one way («Rusina · 5», «Rusina · 7»): they differ for the service only.
public sealed record FoldEntry(string Key, string Title, IReadOnlyList<FoldLine> Lines)
{
    public IReadOnlyList<string> Ways => Lines.Select(l => l.Way).Distinct().OrderBy(w => w, StringComparer.Ordinal).ToList();
}

/// One row of the list. `Key` outlives an update of the subscription. A row of another subscription, or a server with one line, has one entry and nothing to choose.
public sealed record FoldServer(string Key, string Title, IReadOnlyList<FoldEntry> Entries)
{
    public IEnumerable<FoldLine> Lines => Entries.SelectMany(e => e.Lines);
    public bool HasChoice => Entries.Count > 1 || Entries.Any(e => e.Ways.Count > 1);
}

/// What the person picked for a server: empty = «Автоматически». `Line`: the exact line chosen before the lists were folded, kept while the subscription has it.
public sealed record EntryPick(string Entry = "", string Way = "", string Line = "")
{
    public static readonly EntryPick Automatic = new();
    public bool ByHand => Entry.Length > 0 || Way.Length > 0;
}

/// One row per server, the entry inside (owner 2027-01-01, `docs/design/one-row-per-server.md`). Pure, the same rules and cases as Android `ServerFold`. A view over the stored lines: nothing is stored or removed by it.
public static class ServerFold
{
    public static IReadOnlyList<FoldServer> Of(IReadOnlyList<FoldLine> lines)
    {
        var order = new List<string>(); var groups = new Dictionary<string, List<(FoldLine Line, ServerName Name)>>();
        foreach (var line in lines)
        {
            var name = ServerNaming.Parse(line.Name);
            var key = line.Ours && name.Server.Length > 0 ? $"{line.Subscription}\n{name.Server.ToLowerInvariant()}\n{name.Via.ToLowerInvariant()}" : "\n" + line.Id;   // «через Россию» is another road: a row of its own
            if (!groups.TryGetValue(key, out var group)) { groups[key] = group = new(); order.Add(key); } group.Add((line, name));
        }
        return order.Select(key =>
        {
            var group = groups[key]; var first = group[0]; if (!first.Line.Ours) return new FoldServer(key, first.Line.Name, new[] { new FoldEntry("", "", new[] { first.Line }) });
            var entries = group.GroupBy(x => LineFailover.EntryKey(x.Line.Host)).Select(g => new FoldEntry(g.Key, TitleOf(g.Select(x => x.Name).ToList()), g.Select(x => x.Line).ToList())).ToList();
            return new FoldServer(key, (first.Name.Flag.Length > 0 ? first.Name.Flag + " " : "") + first.Name.Server + (first.Name.Via.Length > 0 ? " " + first.Name.Via : ""), entries);
        }).ToList();
    }

    /// «Tiraven» of «Serln · Tiraven · 2»; a server without named entries («Rusina · 5») is its own entry.
    static string TitleOf(IReadOnlyList<ServerName> names) => names.Select(n => n.Variant.Split('·')[0].Trim()).FirstOrDefault(v => v.Length > 0 && !v.All(char.IsDigit)) ?? names[0].Server;

    /// The lines a pick leaves to choose from. A pick that means nothing any more (the entry was taken away) leaves all of them: the person is not left without a connection.
    public static IReadOnlyList<FoldLine> Open(FoldServer server, EntryPick pick)
    {
        var all = server.Lines.ToList(); if (pick.Line.Length > 0 && all.FirstOrDefault(l => l.Id == pick.Line) is { } exact) return new[] { exact };
        var entry = pick.Entry.Length == 0 ? all : server.Entries.Where(e => e.Key == pick.Entry).SelectMany(e => e.Lines).ToList(); if (entry.Count == 0) entry = all;
        var way = pick.Way.Length == 0 ? entry : entry.Where(l => l.Way == pick.Way).ToList(); return way.Count > 0 ? way : entry;
    }

    /// The pick that keeps what was chosen before the lists were folded: this very line, by hand.
    public static EntryPick KeepLine(FoldServer server, string lineId) => server.Entries.FirstOrDefault(e => e.Lines.Any(l => l.Id == lineId)) is { } entry && server.HasChoice ? new(entry.Key, entry.Lines.First(l => l.Id == lineId).Way, lineId) : EntryPick.Automatic;
}
