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
    /// The head start of a NaiveProxy or Hysteria2 line, counted from the first request to its server: after it a spare line is asked beside it (`StartRace`). The line itself keeps its full wait (25 s and 15 s).
    public static readonly TimeSpan StartReady = TimeSpan.FromSeconds(5);
    /// The head start of the WireGuard handshake of an Amnezia line (its full wait is 12 s).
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
            _book[id] = (strikes, now + pause > old.Until ? now + pause : old.Until); return pause;
        }
    }

    /// Out until then, whatever its strikes (`SickExit`: every line of a server whose exit fails).
    public void KeepOut(string id, DateTime until) { lock (_gate) _book[id] = (_book.TryGetValue(id, out var old) ? old.Strikes : 0, until); }

    public bool InBackoff(string id, DateTime now) { lock (_gate) return _book.TryGetValue(id, out var e) && e.Until > now; }
    /// Until when the line is out (null = it is not).
    public DateTime? OutUntil(string id, DateTime now) { lock (_gate) return _book.TryGetValue(id, out var e) && e.Until > now ? e.Until : null; }
}

/// The way back to the person's own server after the app left it because it failed (owner 2026-12-11: «yes, switch back once it works again»). Before this an automatic switch simply became the new
/// selection: after the 01:10–03:46 NaiveProxy outage of 2026-12-08, 6 of 15 reporting installs were still on the replacement days later (vpnbot), because nothing remembered what the person had chosen.
/// Pure: the supervisor feeds it what happened and asks whether the pick is due for a check. Only a FAILURE leave arms the return (a speed switch or a new manual choice does not). The pick is checked
/// rarely and at uneven times, as every check of a server must be (owner 2026-11-19: «check as rarely as possible, randomly»): 3, 5, 10, 20, then every 30 minutes, ±25 %, given up after 24 hours.
/// A return that fails again within `RelapseWindow` goes on with the same schedule instead of starting over, so a half-dead server is not flapped to every three minutes.
public sealed class FailbackPlan
{
    public static readonly TimeSpan[] Schedule = { TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(30) };
    public const double Jitter = 0.25;
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24), RelapseWindow = TimeSpan.FromMinutes(10);

    readonly Random _rng;
    public FailbackPlan(Random? rng = null) { _rng = rng ?? Random.Shared; }
    /// Tests only: the schedule shrunk by this factor (1 = minutes as written).
    public double Scale { get; set; } = 1.0;

    /// The server the person chose themselves ("" = none known yet).
    public string PickId { get; private set; } = "";
    /// Since when the pick is waited for (the first leave of this episode); null = nothing to return to.
    public DateTime? Since { get; private set; }
    /// The server the app moved to by itself while the pick is waited for (a connect to it is not a new choice: the app start or the big button reconnects the line the app chose).
    public string AwayOn { get; private set; } = "";
    public int Checks { get; private set; }
    public DateTime NextAt { get; private set; }
    DateTime? _returnedAt;

    public bool Pending => Since is not null;

    /// The person connected to a server themselves. Returns whether it is a NEW choice (false: the pick itself, or the line the app moved to while the pick is waited for).
    public bool PersonConnected(string id)
    {
        if (id.Length == 0) return false;
        if (Pending && id == AwayOn) return false;
        bool changed = id != PickId; PickId = id; Since = null; AwayOn = ""; Checks = 0; _returnedAt = null; return changed;
    }

    /// The app left `fromId` because it failed and moved to `toId`. Returns true when this armed (or re-armed) the way back to the pick.
    public bool LeftFailed(string fromId, string toId, DateTime now)
    {
        if (PickId.Length == 0) return false;
        if (toId == PickId) { Returned(now); return false; }
        if (Pending) { AwayOn = toId; return false; }   // from one replacement to the next: still waiting for the same pick
        if (fromId != PickId) return false;
        bool relapse = _returnedAt is { } back && now - back < RelapseWindow;
        if (!relapse) { Since = now; Checks = 0; } else { Since = _sinceBeforeReturn ?? now; Checks++; }   // a relapse steps further along the schedule, even when the pick answered its first check
        AwayOn = toId; _returnedAt = null; NextAt = now + Delay(Checks); return true;
    }
    DateTime? _sinceBeforeReturn;

    /// The app moved to `toId` by itself for another reason (a slow server): the pick is reached again if that is where it went.
    public void MovedBy(string toId, DateTime now) { if (!Pending) return; if (toId == PickId) Returned(now); else AwayOn = toId; }

    /// The connection is on the pick again.
    public void Returned(DateTime now) { if (!Pending) return; _sinceBeforeReturn = Since; _returnedAt = now; Since = null; AwayOn = ""; }

    /// Time to check the pick (and still worth it).
    public bool Due(DateTime now) => Pending && now >= NextAt && !Expired(now);
    public bool Expired(DateTime now) => Pending && now - Since!.Value >= GiveUpAfter;

    /// The pick was checked and did not answer: the next check is further away.
    public TimeSpan NoAnswer(DateTime now) { Checks++; var wait = Delay(Checks); NextAt = now + wait; return wait; }
    /// Not checked now (the pick is in its failure back-off, a switch is running): try again at `at`.
    public void Postpone(DateTime at) { if (at > NextAt) NextAt = at; }
    /// Nothing to return to any more (the pick left the list, 24 h passed, the person turned it off).
    public void Stop() { Since = null; AwayOn = ""; Checks = 0; _returnedAt = null; _sinceBeforeReturn = null; }

    public TimeSpan Delay(int checksDone)
    {
        var baseWait = Schedule[Math.Min(checksDone, Schedule.Length - 1)];
        return TimeSpan.FromSeconds(baseWait.TotalSeconds * Scale * (1 + Jitter * (2 * _rng.NextDouble() - 1)));
    }

    /// The state kept on disk (the app may restart while it waits): the pick, since when it is waited for, and where the app went.
    public void Restore(string pickId, DateTime? since, string awayOn, DateTime now)
    {
        PickId = pickId ?? ""; AwayOn = awayOn ?? ""; Checks = 0; _returnedAt = null; _sinceBeforeReturn = null;
        Since = PickId.Length > 0 && since is { } s && now - s < GiveUpAfter ? s : null; if (Since is null) AwayOn = "";
        NextAt = now + Delay(0);
    }
}
