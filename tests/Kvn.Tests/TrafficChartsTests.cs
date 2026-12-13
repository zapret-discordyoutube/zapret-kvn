using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The charts of «История» and of a program's details, on the owner's REAL traffic history (pulled from his PC on 2026-12-13 through the panel PC
/// line; it holds his sites, so it lives only on the test machine: KVN_TRAFFIC_HISTORY points at it and the test is skipped without it).
public class TrafficChartsTests
{
    static TrafficHistory? Real()
    {
        var file = Environment.GetEnvironmentVariable("KVN_TRAFFIC_HISTORY"); if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
        var copy = Path.Combine(Path.GetTempPath(), "kvn-th-" + Guid.NewGuid().ToString("N")[..6] + ".json"); File.Copy(file, copy);
        var h = new TrafficHistory(copy, () => new DateTimeOffset(2026, 12, 13, 17, 30, 0, TimeSpan.Zero)); h.Load(); return h;
    }
    static readonly DateTimeOffset Now = new(2026, 12, 13, 17, 30, 0, TimeSpan.Zero);
    static readonly TimeZoneInfo Msk = TimeZoneInfo.CreateCustomTimeZone("MSK", TimeSpan.FromHours(3), "MSK", "MSK");

    [Fact]
    public void Days_heat_and_programs_add_up_to_the_recorded_bytes_of_the_real_history()
    {
        var h = Real(); if (h is null) return;
        var sessions = h.Sessions(3650); long recorded = sessions.Sum(s => s.Processes.Values.Sum(p => p.Download + p.Upload));
        Assert.True(recorded > 0);
        var days = TrafficCharts.Days(sessions, new DateTime(2026, 12, 1), new DateTime(2026, 12, 13), Now, zone: Msk);
        Assert.Equal(recorded, days.Sum(d => d.Total));
        Assert.Equal(recorded, TrafficCharts.Heat(sessions, Now, zone: Msk).Sum);
        var programs = TrafficCharts.Programs(sessions);
        Assert.Equal(recorded, programs.Sum(p => p.Total));
        Assert.Equal("chrome.exe", programs[0].Exe);
        Assert.Equal(new DateTime(2026, 12, 11), days.OrderByDescending(d => d.Total).First().Day);   // the day of the 274 MB hour (daily_totals agree: 11.12 is the largest)
        Assert.All(days.Where(d => d.Day < new DateTime(2026, 12, 10)), d => Assert.Equal(0, d.Total));
    }

    [Fact]
    public void A_session_that_was_never_closed_ends_where_the_next_one_starts()
    {
        var h = Real(); if (h is null) return;
        var sessions = h.Sessions(3650);
        var unclosed = sessions.OrderBy(s => s.StartedAt, StringComparer.Ordinal).First(); Assert.Null(unclosed.EndedAt);   // 10.12, killed app
        var only = new List<TrafficSession> { unclosed, sessions.OrderBy(s => s.StartedAt, StringComparer.Ordinal).Skip(1).First() };
        var days = TrafficCharts.Days(only.Take(1).Concat(only.Skip(1).Select(s => { var c = s.Copy(); c.Processes.Clear(); return c; })).ToList(), new DateTime(2026, 12, 9), new DateTime(2026, 12, 13), Now, zone: Msk);
        long bytes = unclosed.Processes.Values.Sum(p => p.Download + p.Upload);
        Assert.Equal(bytes, days.Where(d => d.Day <= new DateTime(2026, 12, 11)).Sum(d => d.Total));
        Assert.Equal(0, days.Where(d => d.Day >= new DateTime(2026, 12, 12)).Sum(d => d.Total));
    }

    [Fact]
    public void One_program_only_and_the_route_split()
    {
        var h = Real(); if (h is null) return;
        var sessions = h.Sessions(3650);
        var java = TrafficCharts.Days(sessions, new DateTime(2026, 12, 10), new DateTime(2026, 12, 13), Now, "javaw.exe", Msk);
        Assert.Equal(sessions.Sum(s => s.Processes.TryGetValue("javaw.exe", out var p) ? p.Download + p.Upload : 0), java.Sum(d => d.Mixed));
        Assert.Equal(0, java.Sum(d => d.Vpn + d.Direct));
    }

    [Fact]
    public void Spread_gives_every_hour_its_share_and_sums_back_exactly()
    {
        var parts = new Dictionary<DateTime, long>();
        TrafficCharts.Spread(new DateTime(2026, 12, 11, 12, 30, 0), new DateTime(2026, 12, 11, 15, 0, 0), 1_000_001, (h, b) => parts[h] = parts.GetValueOrDefault(h) + b);
        Assert.Equal(1_000_001, parts.Values.Sum()); Assert.Equal(3, parts.Count);
        Assert.InRange(parts[new DateTime(2026, 12, 11, 12, 0, 0)], 199_000, 201_000);   // half an hour of two and a half
    }
}
