namespace Kvn.Outage;

/// What an attempt of THIS device said about a line.
public enum LineSign
{
    /// Traffic really went through it: a connection that passed its check, a check that was answered.
    Worked,
    /// A whole connection attempt failed because of the line.
    ConnectFailed,
    /// A check of the line got no answer.
    NoAnswer,
}

/// Which lines do not connect from this device (owner 2026-12-22: the client puts the red mark itself, by its own attempts and checks, never by an opinion of the service). Pure rules: no clock, no network, no file. The first success takes the mark
/// away; what was learned in another network does not count; and a line is never blamed for a dead internet: a failure counts only when something else worked within two minutes of it, before or after. The Android twin is
/// `io.github.zapretkvn.outage.LineMarks`; both are held to the "marks" of `shared/outage-cases.json`.
public sealed class LineMarks
{
    /// One failed connection or two unanswered checks: a single lost check is no verdict.
    public const int MarkAt = 2;
    public static readonly TimeSpan ProofWindow = TimeSpan.FromMinutes(2);
    /// A mark nobody has checked again for a day is no longer news: automatic choice may try the line.
    public static readonly TimeSpan KeepFor = TimeSpan.FromHours(24);

    public sealed record Saved(string Line, int Weight, DateTime At);
    sealed class Entry { public int Weight, Waiting; public DateTime At, WaitingAt; }
    readonly Dictionary<string, Entry> _lines = new(StringComparer.Ordinal); DateTime? _proof;

    /// The network the marks belong to; empty = not known yet.
    public string Network { get; private set; } = "";

    /// Another network: everything learned in the last one is forgotten. True when there was something to forget. An empty name is a failed reading, not a change.
    public bool OnNetwork(string network)
    {
        if (network.Length == 0 || network == Network) return false;
        bool first = Network.Length == 0, had = !first && _lines.Count > 0; Network = network; if (first) return false;
        _lines.Clear(); _proof = null; return had;
    }

    /// True when the mark of some line may have changed.
    public bool Note(string line, LineSign sign, DateTime now)
    {
        if (sign == LineSign.Worked) { bool was = _lines.Remove(line); return NetworkWorks(now) || was; }
        if (!_lines.TryGetValue(line, out var e)) _lines[line] = e = new Entry();
        int weight = sign == LineSign.ConnectFailed ? MarkAt : 1;
        if (_proof is { } p && now - p <= ProofWindow) { Count(e, weight, now); return true; }
        e.Waiting = Math.Max(e.Waiting, weight); e.WaitingAt = now; return false;
    }

    /// The internet of this device works (any line answered, a site past the tunnel opened): the failures that waited for this count now, older ones are dropped.
    public bool NetworkWorks(DateTime now)
    {
        _proof = now; bool changed = false;
        foreach (var (line, e) in _lines.ToList())
        {
            if (e.Waiting > 0 && now - e.WaitingAt <= ProofWindow) { Count(e, e.Waiting, e.WaitingAt); changed = true; }
            e.Waiting = 0; if (e.Weight == 0) _lines.Remove(line);
        }
        return changed;
    }

    static void Count(Entry e, int weight, DateTime at) { if (at - e.At > KeepFor) e.Weight = 0; e.Weight = Math.Min(MarkAt, e.Weight + weight); e.At = at; }

    public bool Empty => _lines.Count == 0;
    public bool Marked(string line, DateTime now) => MarkedSince(line, now) is not null;
    /// When the last failure of a marked line was; null = not marked.
    public DateTime? MarkedSince(string line, DateTime now) => _lines.TryGetValue(line, out var e) && e.Weight >= MarkAt && now - e.At <= KeepFor ? e.At : null;

    public IReadOnlyList<Saved> Save(DateTime now) => _lines.Where(x => x.Value.Weight > 0 && now - x.Value.At <= KeepFor).Select(x => new Saved(x.Key, x.Value.Weight, x.Value.At)).ToList();
    public void Load(string network, IEnumerable<Saved> lines) { Network = network; _proof = null; _lines.Clear(); foreach (var s in lines) if (s.Weight > 0) _lines[s.Line] = new Entry { Weight = Math.Min(MarkAt, s.Weight), At = s.At }; }
}
