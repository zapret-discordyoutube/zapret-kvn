namespace Kvn.Services;

/// Fast failover rules, a port of what the Python app released as 0.8.143/0.8.144 (owner decisions 2026-11-29): a line that was just connected or switched to and stays silent is left after about 5 seconds instead of
/// 20 s of warm-up plus 15 s of dead pings; a line that failed is out for 1, then 5, then 10 minutes and never banned for good; the replacement prefers ANOTHER entry (lines of one entry fail together); a connect that fails
/// goes on with another line, at most three lines for one click. The deadline is 5 s now, 3 s once the routes through Russia are gone (one constant).
public static class LineFailover
{
    /// How long after a connect or a switch the line counts as fresh, and from when (the first seconds are the line's own start).
    public static readonly TimeSpan FreshFrom = TimeSpan.FromSeconds(5), FreshWindow = TimeSpan.FromSeconds(60);
    /// A fresh line gives no answer to a request through the tunnel for this long: it is silent (owner: 5 s, 3 s later).
    public static readonly TimeSpan FreshAnswerDeadline = TimeSpan.FromSeconds(5);
    /// For a fresh line no further seconds of failing probes are waited for (a settled line still needs `ConnectionSupervisor.DeadLink`).
    public static readonly TimeSpan FreshDeadLink = TimeSpan.Zero;
    /// Out of the candidate list after the first, second and later failure.
    public static readonly TimeSpan[] Backoff = { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10) };
    /// The first request through a NaiveProxy key of the line the person clicked gets this long when another line can be tried (the full wait is 25 s): about 8 s with one probe step, as in Python 0.8.144.
    public static readonly TimeSpan StartReady = TimeSpan.FromSeconds(5);
    /// The WireGuard handshake of an Amnezia line gets this long when another line can be tried (the full wait is 12 s). Longer than naive's on purpose: the handshake of a healthy cold line is not measured yet (the journal now says how long each one took).
    public static readonly TimeSpan StartReadyAmnezia = TimeSpan.FromSeconds(8);
    /// The same limit as Android's StartupFallbackPolicy: lines tried for one click, the selected one included.
    public const int StartFallbackLines = 3;

    /// Which entry a line goes through: rows are named `<id>.<entry>.<zone>`, so the second label is the entry; an IP address or a short name is its own entry.
    public static string? EntryKey(string? host)
    {
        var value = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant(); if (value.Length == 0) return null;
        if (value.All(ch => char.IsDigit(ch) || ch is '.' or ':' or '[' or ']')) return value;
        var labels = value.Split('.'); return labels.Length >= 3 ? labels[1] : value;
    }
}

/// What failed lately: a line is out of the candidate list for 1, 5 and then 10 minutes (the strike count grows with each failure, it is never banned for good).
public sealed class LineBook
{
    readonly Dictionary<string, (int Strikes, DateTime Until)> _book = new(); readonly object _gate = new();

    /// The line was left as failed: returns how long it stays out.
    public TimeSpan NoteFailure(string id, DateTime now)
    {
        lock (_gate)
        {
            int strikes = (_book.TryGetValue(id, out var old) ? old.Strikes : 0) + 1; var pause = LineFailover.Backoff[Math.Min(strikes, LineFailover.Backoff.Length) - 1];
            _book[id] = (strikes, now + pause); return pause;
        }
    }

    public bool InBackoff(string id, DateTime now) { lock (_gate) return _book.TryGetValue(id, out var e) && e.Until > now; }
}
