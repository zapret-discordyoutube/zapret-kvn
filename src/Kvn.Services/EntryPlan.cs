namespace Kvn.Services;

/// The line a row stands for: the one the program goes through now, or the one it will take at the next connect. «Автоматически» draws by chance, so the draw is made once and kept: the word, the latency and the connect speak of the same line, and the row
/// does not jump at every look. It is drawn anew only when something speaks against it. Pure but for the kept draws; not thread-safe, its owner has one thread. The same rules and cases as Android `EntryPlan`.
public sealed class EntryPlan(EntryPicks picks, Random? rng = null)
{
    readonly Dictionary<string, string> _drawn = new();

    /// `chosen`: the line the program is set to (the person's own pick while a failover keeps them elsewhere). `connected`: the line that carries now, "" = none. `facts`: what is known about a line.
    public FoldLine LineOf(FoldServer server, string chosen, string connected, Func<FoldLine, EntryLine> facts)
    {
        if (connected.Length > 0 && server.Lines.FirstOrDefault(l => l.Id == connected) is { } now) return now;
        var open = ServerFold.Open(server, picks.Of(server, chosen)); if (open.Count == 1) return open[0];
        var before = _drawn.TryGetValue(server.Key, out var kept) && open.Any(l => l.Id == kept) ? kept : picks.LastOf(server);
        var taken = EntryChoice.Choose(open.Select(facts).ToList(), before, rng); if (taken is null) return open[0];   // only lines for the hand: the first one stands for the server
        _drawn[server.Key] = taken.Id; return open.First(l => l.Id == taken.Id);
    }

    /// The line did not connect: it is not the answer of the next look (the caller's facts say `Refused` a moment later, a new draw must not wait for them).
    public void Failed(FoldServer server) => _drawn.Remove(server.Key);
}
