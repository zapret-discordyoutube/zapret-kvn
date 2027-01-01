namespace Kvn.Services;

/// One line of a server of ours, as the choice of the entry sees it (owner 2027-01-01: one row per server, the entry inside, `docs/design/one-row-per-server.md`). `Entry`: the name of the entry («Tiraven»), two lines of one entry (gRPC and WebSocket) share it.
/// `Weight`: how much of the load the service wants here, null = it said nothing. `HandOnly`: a line for the hand only (a Russian exit). `Down`: the service says it does not work. `Refused`: this device could not connect through it (the red mark) or it is in
/// back-off. `Restarting`: its entry restarts soon. `Breaks`: the person's own breaks on it in the last day. `LatencyMs`: measured here, null = never.
public sealed record EntryLine(string Id, string Entry, int? Weight = null, bool HandOnly = false, bool Down = false, bool Refused = false, bool Restarting = false, int Breaks = 0, int? LatencyMs = null);

/// Which line «Автоматически» takes at a NEW connect; a running connection is never moved by it. Pure, the same rules and cases as Android `EntryChoice`.
public static class EntryChoice
{
    /// So many breaks in a day make a line worse than its neighbours; fewer are the weather of any network.
    public const int ManyBreaks = 3;
    /// A latency this much above the best of the server is a reason of its own to prefer another entry.
    public const int SlowerByMs = 120;

    /// Null only when every line is for the hand only. `last`: the line this server worked through before: it is kept while nothing speaks against it, sites remember the address and a change for the sake of a change costs a login.
    public static EntryLine? Choose(IReadOnlyList<EntryLine> lines, string last = "", Random? rng = null)
    {
        var free = lines.Where(l => !l.HandOnly).ToList(); if (free.Count == 0) return null;
        // every wish is dropped only when nothing is left that meets it, the softest first: a server whose lines are all full still connects
        foreach (var wish in new Func<EntryLine, bool>[] { l => Well(l) && !l.Restarting && l.Weight != 0, l => Well(l) && l.Weight != 0, Well, l => !l.Down, _ => true })
        {
            var left = free.Where(wish).ToList(); if (left.Count == 0) continue;
            if (left.FirstOrDefault(l => l.Id == last) is { } before && before.Breaks < ManyBreaks) return before;
            if (left.Any(l => l.Breaks < ManyBreaks)) left = left.Where(l => l.Breaks < ManyBreaks).ToList();
            var measured = left.Where(l => l.LatencyMs is not null).ToList(); if (measured.Count > 0) { int best = measured.Min(l => l.LatencyMs!.Value); left = left.Where(l => l.LatencyMs is null || l.LatencyMs <= best + SlowerByMs).ToList(); }
            return left.Any(l => l.Weight > 0) ? LineWeights.Draw(left, l => l.Weight, rng)[0] : left.OrderBy(l => l.LatencyMs ?? int.MaxValue).First();   // equal ones by chance in proportion to the weight, so that people do not gather on one entry
        }
        return null;
    }
    static bool Well(EntryLine l) => !l.Down && !l.Refused;

    /// The order of the entries after `failed` stopped: the other entries of the same server first (never the failed entry by its other way unless nothing else is left), then the caller goes to other servers.
    public static IReadOnlyList<EntryLine> Instead(IReadOnlyList<EntryLine> lines, string failed, Random? rng = null)
    {
        var entry = lines.FirstOrDefault(l => l.Id == failed)?.Entry; var left = lines.Where(l => l.Id != failed && !l.HandOnly && Well(l)).ToList();
        return LineWeights.Draw(left.Where(l => l.Entry != entry).ToList(), l => l.Weight, rng).Concat(left.Where(l => l.Entry == entry)).ToList();
    }
}
