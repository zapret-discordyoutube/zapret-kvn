using System.Collections.ObjectModel;
using System.Globalization;
using Kvn.Services;
namespace Kvn.Core;

public sealed class SessionRow
{
    public string Date { get; init; } = "";
    public string Node { get; init; } = "";
    /// The country of the server from the flag emoji at the start of its name ("🇳🇱 Hipnil" → "nl"): Windows draws such a flag as the
    /// letters «NL», so the row shows the bundled flag picture instead and the name without the emoji (user report 2026-12-13).
    public string Country => ServerMapper.Country(Node) is { Length: 2 } cc ? cc : "";
    public bool HasFlag => Country.Length == 2 && Flags.File(Country) != null;
    public string NodeText => Country.Length == 2 ? Node.TrimStart()[4..].TrimStart() : Node;
    public string Mode { get; init; } = "";
    public string Duration { get; init; } = "";
    public string Down { get; init; } = "";
    public string Up { get; init; } = "";
    public string Programs { get; init; } = "";
    public bool HasDown { get; init; }
}
public sealed class DayRow
{
    public string Date { get; init; } = "";
    public string Down { get; init; } = "";
    public string Up { get; init; } = "";
}
public sealed class ProgramRow
{
    public string Name { get; init; } = "";
    public string Down { get; init; } = "";
    public string Up { get; init; } = "";
    public string Route { get; init; } = "";
    public string RouteKind { get; init; } = "";
}
/// One program of the running session ("now"): its speed and the total.
public sealed class LiveRow
{
    public string Name { get; init; } = "";
    public string Route { get; init; } = "";
    public string RouteKind { get; init; } = "";
    public string Down { get; init; } = "";
    public string Up { get; init; } = "";
    public string Total { get; init; } = "";
    public string Host { get; init; } = "";
}

/// The page «История»: sessions, days and programs from `TrafficHistory`, and the programs of the running session (port of `ui/history_page.py`). It only shows: the sums and the repairs are in the history.
public sealed class HistoryVM : Obs
{
    readonly TrafficHistory _history; readonly Action<Action> _post; int _period = 1; string _down = "0 B", _up = "0 B", _count = "0";
    public static readonly string[] PeriodNames = { "7 дней", "30 дней", "Всё время" }; static readonly int[] PeriodDays = { 7, 30, 3650 };
    public string[] Periods => PeriodNames;
    ObservableCollection<SessionRow> _sessions = new(); ObservableCollection<DayRow> _days = new(); ObservableCollection<ProgramRow> _programs = new(); int _refreshGeneration;
    /// Whole lists, replaced at once by a background refresh (one reset of each list instead of an item-by-item fill on the window thread).
    public ObservableCollection<SessionRow> Sessions { get => _sessions; private set => Set(ref _sessions, value); } public ObservableCollection<DayRow> Days { get => _days; private set => Set(ref _days, value); } public ObservableCollection<ProgramRow> Programs { get => _programs; private set => Set(ref _programs, value); } public ObservableCollection<LiveRow> Live { get; } = new();
    public Cmd RefreshCmd { get; }
    public HistoryVM(TrafficHistory history, Action<Action> post) { _history = history; _post = post; RefreshCmd = new Cmd(Refresh); Refresh(); }

    public int PeriodIndex { get => _period; set { if (Set(ref _period, Math.Clamp(value, 0, 2))) Refresh(); } }
    public string TotalDown { get => _down; private set => Set(ref _down, value); } public string TotalUp { get => _up; private set => Set(ref _up, value); } public string SessionCount { get => _count; private set => Set(ref _count, value); }
    public bool HasLive => Live.Count > 0; public bool NoLive => Live.Count == 0; public bool NoSessions => Sessions.Count == 0; public bool NoDays => Days.Count == 0; public bool NoPrograms => Programs.Count == 0;

    public static string FormatBytes(long bytes) => ByteFormat.Format(bytes);
    public static string FormatSpeed(double bytesPerSecond) => bytesPerSecond < 1 ? "—" : FormatBytes((long)bytesPerSecond) + "/с";
    static string FormatDate(string iso)
    {
        if (iso.Length == 0) return "";
        return DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : iso[..Math.Min(16, iso.Length)];
    }
    static string FormatDuration(string start, string? end)
    {
        if (start.Length == 0 || !DateTimeOffset.TryParse(start, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var s)) return "";
        var e = end is { Length: > 0 } && DateTimeOffset.TryParse(end, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : DateTimeOffset.UtcNow;
        int total = (int)(e - s).TotalSeconds; if (total < 0) return ""; int h = total / 3600, m = total % 3600 / 60, sec = total % 60;
        return h > 0 ? $"{h}ч {m}м" : m > 0 ? $"{m}м {sec}с" : $"{sec}с";
    }
    static string ModeText(string mode) => mode switch { "xray" => "Прокси", "xray-tun" => "TUN (xray)", "singbox" => "TUN (sing-box)", "singbox-proxy" => "Прокси (sing-box)", "tun2socks" => "TUN (tun2socks)", _ => mode };
    static string RouteText(string route) => route switch { "proxy" => "VPN", "direct" => "Прямой", "mixed" => "Смешанный", _ => route };
    static string RouteKind(string route) => route switch { "proxy" => "good", "direct" => "none", "mixed" => "mid", _ => "none" };

    /// Reads the history and builds every row on a background thread, then swaps the finished lists in on the window thread (owner 2026-12-03: «move the work out of the UI thread, lazy background loading»; it ran
    /// on the window thread at app start and at every refresh). A later refresh wins over an earlier one still running.
    public void Refresh()
    {
        int generation = ++_refreshGeneration; int days = PeriodDays[_period];
        Task.Run(() => Build(days)).ContinueWith(t => { if (t.IsCompletedSuccessfully) _post(() => { if (generation == _refreshGeneration) Apply(t.Result); }); }, TaskScheduler.Default);
    }

    sealed record Built(string Down, string Up, string Count, List<SessionRow> Sessions, List<DayRow> Days, List<ProgramRow> Programs, Charts Charts);

    /// The charts of the page and their one-line answers (user request 2026-12-13: «where the most is, where the peaks are»).
    public sealed record Charts(List<DayBar> Days, HeatMap Heat, List<ProgramBar> Programs, string PeakDay, string PeakHour, string TopProgram, string VpnShare);
    Charts _charts = new(new(), new HeatMap(new long[7, 24]), new(), "", "", "", "");
    public object DayBars => _charts.Days; public object Heat => _charts.Heat; public object ProgramBars => _charts.Programs;
    public string PeakDayText => _charts.PeakDay; public string PeakHourText => _charts.PeakHour; public string TopProgramText => _charts.TopProgram; public string VpnShareText => _charts.VpnShare;
    public bool HasCharts => _charts.Days.Any(d => d.Total > 0);

    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    static readonly string[] WeekdayNames = { "понедельник", "вторник", "среда", "четверг", "пятница", "суббота", "воскресенье" };

    /// Builds the charts from the sessions of the period; the day range starts at the first session when the period reaches further back.
    public static Charts BuildCharts(IReadOnlyList<TrafficSession> sessions, int days, DateTimeOffset now)
    {
        var today = now.ToLocalTime().Date; var from = today.AddDays(-(days - 1));
        var firstSession = sessions.Select(s => DateTimeOffset.TryParse(s.StartedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToLocalTime().Date : today).DefaultIfEmpty(today).Min();
        if (firstSession > from) from = firstSession;
        if ((today - from).TotalDays < 6) from = today.AddDays(-6);   // at least a week of calendar, so a fresh install still shows a rhythm
        var dayBars = TrafficCharts.Days(sessions, from, today, now); var heat = TrafficCharts.Heat(sessions, now); var programs = TrafficCharts.Programs(sessions);
        string peakDay = "", peakHour = "", top = "", vpn = "";
        var best = dayBars.OrderByDescending(d => d.Total).FirstOrDefault();
        if (best is { Total: > 0 }) peakDay = $"{best.Day.ToString("d MMMM", Ru)} — {ProgramsVM.FormatBytes(best.Total)}";
        long max = 0; int bd = -1, bh = -1; for (int d = 0; d < 7; d++) for (int h = 0; h < 24; h++) if (heat.Cells[d, h] > max) { max = heat.Cells[d, h]; bd = d; bh = h; }
        if (bd >= 0) peakHour = $"{WeekdayNames[bd]}, {bh:00}–{(bh + 1) % 24:00} ч";
        long all = programs.Sum(p => p.Total);
        if (all > 0) { var p0 = programs[0]; top = $"{p0.Exe} — {Math.Round(100.0 * p0.Total / all)} %"; vpn = $"{Math.Round(100.0 * programs.Sum(p => p.Vpn) / all)} %"; }
        return new Charts(dayBars, heat, programs, peakDay, peakHour, top, vpn);
    }

    void Apply(Built b)
    {
        TotalDown = b.Down; TotalUp = b.Up; SessionCount = b.Count; Sessions = new(b.Sessions); Days = new(b.Days); Programs = new(b.Programs); _charts = b.Charts;
        Raise(nameof(NoSessions), nameof(NoDays), nameof(NoPrograms), nameof(DayBars), nameof(Heat), nameof(ProgramBars), nameof(PeakDayText), nameof(PeakHourText), nameof(TopProgramText), nameof(VpnShareText), nameof(HasCharts));
    }

    Built Build(int days)
    {
        var sessions = _history.Sessions(days).OrderByDescending(s => s.StartedAt, StringComparer.Ordinal).ToList();
        var rows = new List<SessionRow>(sessions.Count);
        foreach (var s in sessions)
        {
            var names = s.Processes.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(); var programs = string.Join(", ", names.Take(5)) + (names.Count > 5 ? $" (+{names.Count - 5})" : "");
            rows.Add(new SessionRow { Date = FormatDate(s.StartedAt), Node = s.NodeName, Mode = ModeText(s.Mode), Duration = FormatDuration(s.StartedAt, s.EndedAt), Down = FormatBytes(s.TotalDownload), Up = FormatBytes(s.TotalUpload), Programs = programs, HasDown = s.TotalDownload > 0 });
        }
        var dayRows = new List<DayRow>(); foreach (var (date, t) in _history.DailyTotals(days).OrderByDescending(kv => kv.Key, StringComparer.Ordinal)) dayRows.Add(new DayRow { Date = date, Down = FormatBytes(t.Download), Up = FormatBytes(t.Upload) });
        var programRows = new List<ProgramRow>(); foreach (var (exe, t) in _history.ProcessTotals(days).OrderByDescending(kv => kv.Value.Download)) programRows.Add(new ProgramRow { Name = exe, Down = FormatBytes(t.Download), Up = FormatBytes(t.Upload), Route = RouteText(t.Route), RouteKind = RouteKind(t.Route) });
        return new Built(FormatBytes(sessions.Sum(s => s.TotalDownload)), FormatBytes(sessions.Sum(s => s.TotalUpload)), sessions.Count.ToString(), rows, dayRows, programRows, BuildCharts(sessions, days, DateTimeOffset.Now));
    }

    /// The programs of the running session, every two seconds; an empty list when the tunnel is off.
    public void SetLive(IReadOnlyList<ProcessTrafficSnapshot>? stats)
    {
        Live.Clear();
        if (stats is not null) foreach (var p in stats.Take(12)) Live.Add(new LiveRow { Name = p.Exe, Route = RouteText(p.Route), RouteKind = RouteKind(p.Route), Down = FormatSpeed(p.DownSpeed), Up = FormatSpeed(p.UpSpeed), Total = FormatBytes(p.Download + p.Upload), Host = p.TopHost });
        Raise(nameof(HasLive), nameof(NoLive));
    }
}
