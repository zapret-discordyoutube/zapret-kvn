namespace Kvn.Outage;

/// The exit of a line loses part of the new connections while the tunnel and what is open live on (an exit of 2026-12-29, attacks of five minutes every 20-60: YouTube, 1.1.1.1 and 8.8.8.8 did not answer at all, 9.9.9.9 always did).
/// `SilentLine` misses it: something new IS answered. The sign: of the connections opened in the last `WindowMs` at least `UnansweredMin` to `SitesMin` different sites never got a byte, and they are `Share` or more of those that can be
/// judged. An alarm only starts a check of its own: the check sites asked at once through the line, twice. The Android twin is `io.github.zapretkvn.outage.SickExit` (its replay: 7 alarms in a week
/// of one phone, 4 went on in the next minute). Pure, the same snapshots as `SilentLine`, not thread-safe.
public sealed class SickExit
{
    /// False turns the rule off as a whole.
    public const bool Enabled = true;
    public const long WindowMs = 30_000, CooldownMs = 10 * 60_000;
    public const int UnansweredMin = 5, SitesMin = 3;
    /// How many of the asked sites must say nothing, twice in a row with `AgainAfter` between: all but one, because such an exit always answers for some addresses (2026-12-31; until then two of three, once).
    public static int SilentOf(int sites) => Math.Max(2, sites - 1);
    public static readonly TimeSpan AgainAfter = TimeSpan.FromSeconds(4);
    public const double Share = 0.6;
    /// How long the sites of the check may take, and how long the lines of this exit are out: the attacks come back after 20-60 minutes.
    public static readonly TimeSpan CheckWait = TimeSpan.FromSeconds(10), Out = TimeSpan.FromHours(1);
    readonly Dictionary<string, LineFlow> _recent = new(); long _lastAt, _alarmAt;

    public void Reset() { _recent.Clear(); _lastAt = 0; }

    public SilentLineAlarm? Observe(IReadOnlyList<LineFlow> flows, long now)
    {
        if (now < _lastAt || now - _lastAt > SilentLine.MaxGapMs) Reset();
        _lastAt = now; foreach (var f in flows) _recent[f.Id] = f;
        foreach (var old in _recent.Values.Where(f => now - f.CreatedAt > WindowMs).ToList()) _recent.Remove(old.Id);
        if (_alarmAt != 0 && now - _alarmAt is >= 0 and < CooldownMs) return null;
        var waiting = _recent.Values.Where(f => f.Downlink == 0 && f.Uplink > 0 && (f.ClosedAt == 0 ? now : f.ClosedAt) - f.CreatedAt >= SilentLine.WaitMs).ToList(); int answered = _recent.Values.Count(f => f.Downlink > 0);
        int sites = waiting.Select(f => SiteOf(f.Destination)).Distinct().Count(); if (waiting.Count < UnansweredMin || sites < SitesMin || waiting.Count < Share * (waiting.Count + answered)) return null;
        _alarmAt = now; return new(waiting.Select(f => f.Id).ToList(), sites, now - waiting.Min(f => f.CreatedAt), true);
    }

    /// `i.ytimg.com:443` -> `ytimg.com`, `142.250.1.5:443` -> `142.250.1`: ten names of one site are one site.
    public static string SiteOf(string destination)
    {
        var host = destination.Count(c => c == ':') == 1 ? destination[..destination.IndexOf(':')] : destination; var labels = host.Trim('[', ']', '.').Split('.');
        return labels.Length == 4 && labels.All(l => l.Length > 0 && l.All(char.IsAsciiDigit)) ? string.Join('.', labels.Take(3)) : string.Join('.', labels.TakeLast(2)).ToLowerInvariant();
    }
}
