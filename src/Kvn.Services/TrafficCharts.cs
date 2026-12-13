using System.Globalization;
namespace Kvn.Services;

/// The three ways traffic went, as the history records them per program and session: through the tunnel, past it, or both.
public enum RouteSlot { Vpn = 0, Direct = 1, Mixed = 2 }

/// One day of the «по дням» chart: bytes (download + upload) by route.
public sealed record DayBar(DateTime Day, long Vpn, long Direct, long Mixed) { public long Total => Vpn + Direct + Mixed; }

/// One program of the «программы» chart: bytes by route over the period.
public sealed record ProgramBar(string Exe, long Vpn, long Direct, long Mixed) { public long Total => Vpn + Direct + Mixed; }

/// The hour-of-week map: [weekday Monday = 0, hour 0..23] bytes, local time.
public sealed record HeatMap(long[,] Cells) { public long Max { get { long m = 0; foreach (var v in Cells) m = Math.Max(m, v); return m; } } public long Sum { get { long s = 0; foreach (var v in Cells) s += v; return s; } } }

/// The numbers behind the charts of «История» and of a program's details (user request 2026-12-13: «where the most is, where the peaks are»).
/// Pure: reads finished sessions, never the disk. A session's bytes are spread evenly over its own time, hour by hour, so a 40-hour session
/// lands on the hours and days it really ran instead of all on the day it started; the spread sums back to the recorded bytes exactly.
public static class TrafficCharts
{
    public static RouteSlot SlotOf(string route) => route switch { "proxy" => RouteSlot.Vpn, "direct" => RouteSlot.Direct, _ => RouteSlot.Mixed };

    /// Every day from [from] to [to] (local dates, both included), zero days kept so the bars keep the calendar's rhythm; [exe] = one program only.
    public static List<DayBar> Days(IEnumerable<TrafficSession> sessions, DateTime from, DateTime to, DateTimeOffset now, string? exe = null, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local; var first = from.Date; var last = to.Date; if (last < first) (first, last) = (last, first);
        int count = (int)(last - first).TotalDays + 1; var acc = new long[count, 3];
        foreach (var (start, end, slot, bytes) in Pieces(sessions, now, exe, zone))
            Spread(start, end, bytes, (hour, part) => { int i = (int)(hour.Date - first).TotalDays; if (i >= 0 && i < count) acc[i, (int)slot] += part; });
        var list = new List<DayBar>(count); for (int i = 0; i < count; i++) list.Add(new DayBar(first.AddDays(i), acc[i, 0], acc[i, 1], acc[i, 2]));
        return list;
    }

    /// Bytes by weekday and hour of the day (local time).
    public static HeatMap Heat(IEnumerable<TrafficSession> sessions, DateTimeOffset now, string? exe = null, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local; var cells = new long[7, 24];
        foreach (var (start, end, _, bytes) in Pieces(sessions, now, exe, zone))
            Spread(start, end, bytes, (hour, part) => cells[((int)hour.DayOfWeek + 6) % 7, hour.Hour] += part);
        return new HeatMap(cells);
    }

    /// The [top] busiest programs by bytes, the rest folded into one «другие» bar (never more distinct bars than a reader can tell apart).
    public static List<ProgramBar> Programs(IEnumerable<TrafficSession> sessions, int top = 8, string otherName = "Другие")
    {
        var by = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sessions) foreach (var (exe, p) in s.Processes)
        {
            if (!by.TryGetValue(exe, out var v)) by[exe] = v = new long[3];
            v[(int)SlotOf(p.Route)] += Math.Max(0, p.Download) + Math.Max(0, p.Upload);
        }
        var ranked = by.Select(kv => new ProgramBar(kv.Key, kv.Value[0], kv.Value[1], kv.Value[2])).Where(b => b.Total > 0).OrderByDescending(b => b.Total).ThenBy(b => b.Exe, StringComparer.OrdinalIgnoreCase).ToList();
        if (ranked.Count <= top + 1) return ranked;
        var rest = ranked.Skip(top).ToList();
        return ranked.Take(top).Append(new ProgramBar(otherName, rest.Sum(b => b.Vpn), rest.Sum(b => b.Direct), rest.Sum(b => b.Mixed))).ToList();
    }

    /// Each program of each session as (local start, local end, route, bytes).
    /// A session without an end that is not the last one was never closed (the app was killed): it ends where the next one starts, not «now»
    /// (the owner's real history has such a session from 10.12 followed by two days of others; read as running it smeared over three days).
    static IEnumerable<(DateTime Start, DateTime End, RouteSlot Slot, long Bytes)> Pieces(IEnumerable<TrafficSession> sessions, DateTimeOffset now, string? exe, TimeZoneInfo zone)
    {
        static DateTimeOffset? At(string? iso) => iso is { Length: > 0 } && DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        var ordered = sessions.Select(s => (Session: s, Start: At(s.StartedAt))).Where(x => x.Start is not null).OrderBy(x => x.Start).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            var s = ordered[i].Session; var a = ordered[i].Start!.Value;
            var b = At(s.EndedAt) ?? (i + 1 < ordered.Count ? ordered[i + 1].Start!.Value : now);
            if (b < a) b = a;
            var start = TimeZoneInfo.ConvertTime(a, zone).DateTime; var end = TimeZoneInfo.ConvertTime(b, zone).DateTime;
            foreach (var (name, p) in s.Processes)
            {
                if (exe is not null && !string.Equals(name, exe, StringComparison.OrdinalIgnoreCase)) continue;
                long bytes = Math.Max(0, p.Download) + Math.Max(0, p.Upload); if (bytes > 0) yield return (start, end, SlotOf(p.Route), bytes);
            }
        }
    }

    /// Splits [bytes] over the clock hours that [start, end) touches, in proportion to the time spent in each; the last hour takes the rounding
    /// remainder so the parts add up to [bytes]. A zero-length session puts everything in its starting hour. Capped at 400 days of hours.
    public static void Spread(DateTime start, DateTime end, long bytes, Action<DateTime, long> add)
    {
        var hour = new DateTime(start.Year, start.Month, start.Day, start.Hour, 0, 0, start.Kind);
        double total = (end - start).TotalSeconds;
        if (total <= 0) { add(hour, bytes); return; }
        long given = 0; int guard = 24 * 400;
        while (hour < end && guard-- > 0)
        {
            var next = hour.AddHours(1); var a = start > hour ? start : hour; var b = end < next ? end : next;
            bool lastHour = next >= end || guard == 0;
            long part = lastHour ? bytes - given : Math.Min(bytes - given, (long)Math.Round(bytes * (b - a).TotalSeconds / total));
            if (part > 0) add(hour, part); given += part; hour = next;
            if (lastHour) break;
        }
    }
}
