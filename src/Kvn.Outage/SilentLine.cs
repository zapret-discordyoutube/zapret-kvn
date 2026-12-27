namespace Kvn.Outage;

/// One TCP connection through the line. `ClosedAt` = 0 while it is open; times in milliseconds.
public sealed record LineFlow(string Id, string Destination, long CreatedAt, long ClosedAt, long Uplink, long Downlink);

/// `Waiting`: ids of the connections without an answer. `LineCarries`: something else still comes through the line.
public sealed record SilentLineAlarm(IReadOnlyList<string> Waiting, int Destinations, long SilentForMs, bool LineCarries);

/// The line does not answer while the programs only wait (two field cases of 2026-12-27). Either nothing comes for anybody: three connections, or connections to two sites, sent their first request and never got a byte, and in the
/// same time not a byte came down at all. Or an old download still comes and no new request is answered: four new connections to two sites or more never got a byte, and no connection opened since the first of them did.
/// A connection that was answered before and waits (a push channel, a long request) counts in neither. An alarm only starts a remedy that does not hurt a line which is merely slow. The Android twin is
/// `io.github.zapretkvn.outage.SilentLine`; both are held to the same pieces of real journals, `shared/silent-line-cases.json`. Pure, not thread-safe.
public sealed class SilentLine
{
    /// Snapshots come every 1.5-5 s, `MaxGapMs` = a sleeping computer; `NoiseBytes` = less than this in one snapshot is a keep-alive, not an answer.
    public const long WaitMs = 4_750, CooldownMs = 60_000, MaxGapMs = 12_000, NewMs = 20_000, NoiseBytes = 512;
    public const int WaitingMin = 3, NewMin = 4, DestinationsMin = 2;
    readonly Dictionary<string, long> _seen = new(); readonly Dictionary<string, LineFlow> _recent = new(); long _lastAt, _lastDownAt, _alarmAt;

    /// Another line or another network: what was seen says nothing any more. The pause between alarms stays.
    public void Reset() { _seen.Clear(); _recent.Clear(); _lastAt = 0; }

    public SilentLineAlarm? Observe(IReadOnlyList<LineFlow> flows, long now)
    {
        if (now < _lastAt || now - _lastAt > MaxGapMs) Reset();
        bool first = _lastAt == 0; long previousAt = _lastAt; _lastAt = now;
        long came = flows.Sum(f => Math.Max(0, f.Downlink - _seen.GetValueOrDefault(f.Id)));
        _seen.Clear(); foreach (var f in flows) if (f.ClosedAt == 0) _seen[f.Id] = f.Downlink;
        if (first || came >= NoiseBytes) _lastDownAt = now;
        foreach (var f in flows) _recent[f.Id] = f;
        foreach (var old in _recent.Values.Where(f => now - f.CreatedAt > NewMs).ToList()) _recent.Remove(old.Id);
        if (first || _alarmAt != 0 && now - _alarmAt is >= 0 and < CooldownMs) return null;
        var alarm = NothingComes(flows, previousAt, now) ?? NothingNewIsAnswered(now); if (alarm is not null) _alarmAt = now; return alarm;
    }

    SilentLineAlarm? NothingComes(IReadOnlyList<LineFlow> flows, long previousAt, long now)
    {
        long silentFor = now - _lastDownAt; if (silentFor < WaitMs) return null;
        var waiting = flows.Where(f => Unanswered(f, now) && (f.ClosedAt == 0 || f.ClosedAt > previousAt)).ToList(); int destinations = waiting.Select(f => f.Destination).Distinct().Count();
        // one site that does not answer is that site's trouble; a page opens several connections to one site at once
        return waiting.Count < WaitingMin && destinations < DestinationsMin ? null : new(waiting.Select(f => f.Id).ToList(), destinations, silentFor, false);
    }

    SilentLineAlarm? NothingNewIsAnswered(long now)
    {
        var waiting = _recent.Values.Where(f => Unanswered(f, now)).ToList(); int destinations = waiting.Select(f => f.Destination).Distinct().Count();
        if (waiting.Count < NewMin || destinations < DestinationsMin) return null;
        long since = waiting.Min(f => f.CreatedAt); if (_recent.Values.Any(f => f.Downlink > 0 && f.CreatedAt >= since)) return null;
        return new(waiting.Select(f => f.Id).ToList(), destinations, now - since, true);
    }

    static bool Unanswered(LineFlow f, long now) => f.Downlink == 0 && f.Uplink > 0 && (f.ClosedAt == 0 ? now : f.ClosedAt) - f.CreatedAt >= WaitMs;
}
