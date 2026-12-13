using System.Collections.ObjectModel;
using System.Globalization;
using Kvn.Services;
namespace Kvn.Core;

/// One site of a program, in its details.
public sealed class ProgramHost
{
    public string Host { get; init; } = "";
    public string Bytes { get; init; } = "";
    /// The share of the program's busiest site, 0..1 (the bar under the name).
    public double Share { get; init; }
    public double BarWidth => Math.Max(2, Share * 160);
    /// Copies the site's name (a click on it, or the copy button at the end of its line; user request 2026-12-13).
    public Action<string>? OnCopy { get; init; }
    public Cmd CopyCmd => new(() => OnCopy?.Invoke(Host));
}

/// One program of the «Программы» page and of the dashboard block: who it is (file, real name, icon by its path), how its traffic went, how fast it moves now, its share and its busiest sites.
/// The same object stays for the same program while live readings come in, so a row does not flicker: only its numbers change.
public sealed class ProgramItem : Obs
{
    public string Key { get; init; } = "";
    public string Exe { get; init; } = "";
    string _path = "", _title = "", _route = "direct", _down = "", _up = "", _total = "", _speed = "", _share = "", _host = "", _last = "", _conns = "";
    double _shareValue, _bytesPerSecond; long _totalBytes; bool _expanded, _live;
    /// The file of the program: its icon is drawn from it (empty: a letter instead).
    public string Path { get => _path; set { if (Set(ref _path, value)) Raise(nameof(HasPath)); } }
    /// The name the program gives itself (its file description, «Google Chrome»), else its file name without «.exe».
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Letter => Title.Length > 0 ? char.ToUpperInvariant(Title[0]).ToString() : "?";
    public string Route { get => _route; set { if (Set(ref _route, value)) Raise(nameof(RouteText), nameof(RouteKind)); } }
    public string RouteText => _route switch { "proxy" => "через VPN", "direct" => "напрямую", _ => "VPN и напрямую" };
    public string RouteKind => _route switch { "proxy" => "good", "direct" => "none", _ => "mid" };
    public string DownText { get => _down; set => Set(ref _down, value); }
    public string UpText { get => _up; set => Set(ref _up, value); }
    public string TotalText { get => _total; set => Set(ref _total, value); }
    public long TotalBytes { get => _totalBytes; set => Set(ref _totalBytes, value); }
    /// Download speed now («1,2 МБ/с»), «—» when quiet; only for the running session.
    public string SpeedText { get => _speed; set => Set(ref _speed, value); }
    public double BytesPerSecond { get => _bytesPerSecond; set { if (Set(ref _bytesPerSecond, value)) Raise(nameof(Active)); } }
    /// Moving data right now: the row's dot glows.
    public bool Active => _bytesPerSecond >= 1024;
    public string ShareText { get => _share; set => Set(ref _share, value); }
    /// Its share of the traffic of the list, 0..1: the bar.
    public double Share { get => _shareValue; set { if (Set(ref _shareValue, value)) Raise(nameof(ShareWidth)); } }
    public double ShareWidth => Math.Max(3, _shareValue * 96);
    public string TopHost { get => _host; set => Set(ref _host, value); }
    public string LastSeen { get => _last; set => Set(ref _last, value); }
    public string Connections { get => _conns; set => Set(ref _conns, value); }
    /// Has open connections now.
    public bool Live { get => _live; set => Set(ref _live, value); }
    public bool Expanded { get => _expanded; set { if (Set(ref _expanded, value)) { Raise(nameof(Collapsed)); if (value) OnExpand?.Invoke(this); } } }
    object? _dayBars; string _peak = "";
    /// The program's traffic by day, stacked by route (the chart in its details; user request 2026-12-13), filled when the row opens.
    public object? DayBars { get => _dayBars; set { if (Set(ref _dayBars, value)) Raise(nameof(HasDayBars)); } }
    public bool HasDayBars => _dayBars is IReadOnlyList<DayBar> d && d.Any(x => x.Total > 0);
    /// «Пик: 12 декабря — 205,7 МБ · чаще всего вечером, 21–22 ч».
    public string PeakText { get => _peak; set => Set(ref _peak, value); }
    internal Action<ProgramItem>? OnExpand;
    public bool Collapsed => !_expanded;
    public ObservableCollection<ProgramHost> Hosts { get; } = new();
    public bool HasHosts => Hosts.Count > 0;
    public Cmd ToggleCmd => new(() => Expanded = !Expanded);
    internal Func<ProgramItem, bool, Task>? OnRoute; internal Action<string>? OnReveal; internal Action<string>? OnCopyHost;
    public Cmd VpnCmd => Cmd.Async(() => OnRoute?.Invoke(this, true) ?? Task.CompletedTask);
    public Cmd DirectCmd => Cmd.Async(() => OnRoute?.Invoke(this, false) ?? Task.CompletedTask);
    public Cmd RevealCmd => new(() => { if (Path.Length > 0) OnReveal?.Invoke(Path); });
    public bool HasPath => Path.Length > 0;

    internal void SetHosts(IReadOnlyList<(string Host, long Bytes)> hosts)
    {
        if (hosts.Count == Hosts.Count && hosts.Select(h => h.Host).SequenceEqual(Hosts.Select(h => h.Host)) && !_expanded) return;   // a closed row needs only the order of its sites
        long top = hosts.Count > 0 ? Math.Max(1, hosts[0].Bytes) : 1; Hosts.Clear();
        foreach (var (h, b) in hosts) Hosts.Add(new ProgramHost { Host = h, Bytes = ProgramsVM.FormatBytes(b), Share = (double)b / top, OnCopy = OnCopyHost });
        Raise(nameof(HasHosts));
    }
}

/// The «Программы» page and the dashboard block: which programs use the connection and how much, now (the live reading of the core's connections, every two seconds) or over a period of the
/// traffic history (owner 2026-12-07: «a nice table with app icons and traffic amounts, saved, a fully-fledged interactive window»). Live numbers reach the window only while someone looks
/// (the page open or the dashboard shown, and the window visible): a minimised app does no work for a list nobody sees.
public sealed class ProgramsVM : Obs
{
    readonly TrafficHistory _history; readonly Action<Action> _post;
    public static readonly string[] PeriodNames = { "Сейчас", "24 часа", "7 дней", "30 дней", "Всё время" }; static readonly int[] PeriodDays = { 0, 1, 7, 30, 3650 };
    public static readonly string[] SortNames = { "По трафику", "По скорости", "По имени" };
    public string[] Periods => PeriodNames; public string[] Sorts => SortNames;
    int _period, _sort, _generation; string _query = "", _summary = "", _total = "", _vpn = "", _direct = "", _count = "";
    IReadOnlyList<ProcessTrafficSnapshot> _live = Array.Empty<ProcessTrafficSnapshot>(); bool _pageShown, _dashShown, _windowShown = true, _stale = true;
    static readonly Dictionary<string, string> Titles = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<ProgramItem> Items { get; } = new();
    /// The dashboard block: the busiest programs of the running session.
    public ObservableCollection<ProgramItem> Top { get; } = new();
    public bool NoItems => Items.Count == 0; public bool HasItems => Items.Count > 0; public bool NoTop => Top.Count == 0; public bool HasTop => Top.Count > 0;
    public bool IsLivePeriod => _period == 0;
    public string FourthColumn => _period == 0 ? "Сейчас" : "Последний раз";
    public string EmptyText => _period == 0 ? "Программы появятся, когда VPN включён и они начнут выходить в сеть" : "За этот период записей нет";
    public string CountText { get => _count; private set => Set(ref _count, value); }
    public string TotalText { get => _total; private set => Set(ref _total, value); }
    public string ViaVpnText { get => _vpn; private set => Set(ref _vpn, value); }
    public string DirectText { get => _direct; private set => Set(ref _direct, value); }
    public string SummaryText { get => _summary; private set => Set(ref _summary, value); }

    public ProgramsVM(TrafficHistory history, Action<Action> post) { _history = history; _post = post; }

    /// The chart of one program: its days over the page's period (at least two weeks, so one day is not a lone bar) and its busiest hour, built off the window thread.
    void LoadCharts(ProgramItem item)
    {
        int days = Math.Max(14, Math.Min(PeriodDays[_period], 90)); var exe = item.Exe;
        Task.Run(() =>
        {
            var now = DateTimeOffset.Now; var sessions = _history.Sessions(days); var today = now.ToLocalTime().Date;
            var bars = TrafficCharts.Days(sessions, today.AddDays(-(days - 1)), today, now, exe); var heat = TrafficCharts.Heat(sessions, now, exe);
            var best = bars.OrderByDescending(b => b.Total).FirstOrDefault(); long max = 0; int bh = -1; long[] byHour = new long[24];
            for (int d = 0; d < 7; d++) for (int h = 0; h < 24; h++) byHour[h] += heat.Cells[d, h];
            for (int h = 0; h < 24; h++) if (byHour[h] > max) { max = byHour[h]; bh = h; }
            var ru = CultureInfo.GetCultureInfo("ru-RU");
            var peak = best is { Total: > 0 } ? $"Пик: {best.Day.ToString("d MMMM", ru)} — {FormatBytes(best.Total)}" + (bh >= 0 ? $" · чаще всего {bh:00}–{(bh + 1) % 24:00} ч" : "") : "";
            return (bars, peak);
        }).ContinueWith(t => { if (t.IsCompletedSuccessfully) _post(() => { item.DayBars = t.Result.bars; item.PeakText = t.Result.peak; }); }, TaskScheduler.Default);
    }
    /// What a row's buttons do (set by the main view model: the routing rule, the file in Explorer).
    public Func<string, string, bool, Task>? RouteProgram { get; set; } public Action<string>? RevealFile { get; set; } public Action<string>? CopyHost { get; set; }

    public int PeriodIndex { get => _period; set { if (Set(ref _period, Math.Clamp(value, 0, PeriodNames.Length - 1))) { Raise(nameof(IsLivePeriod), nameof(EmptyText), nameof(FourthColumn)); Items.Clear(); Refresh(); } } }
    public int SortIndex { get => _sort; set { if (Set(ref _sort, Math.Clamp(value, 0, SortNames.Length - 1))) Refresh(); } }
    public string Query { get => _query; set { if (Set(ref _query, value ?? "")) Refresh(); } }

    bool Watched => _windowShown && (_pageShown || _dashShown);
    public void SetPageShown(bool shown) { _pageShown = shown; CatchUp(); }
    public void SetDashboardShown(bool shown) { _dashShown = shown; CatchUp(); }
    public void SetWindowShown(bool shown) { _windowShown = shown; CatchUp(); }
    void CatchUp() { if (Watched && _stale) Refresh(); }

    /// A live reading of the core (every two seconds while connected), on any thread. Kept; shown only when someone looks.
    public void OnLive(IReadOnlyList<ProcessTrafficSnapshot>? snaps)
    {
        foreach (var s in snaps ?? Array.Empty<ProcessTrafficSnapshot>()) _ = TitleOf(s.Exe, s.Path);   // the file's description is read once, here, off the window thread
        _post(() => { _live = snaps ?? Array.Empty<ProcessTrafficSnapshot>(); if (!Watched) { _stale = true; return; } ApplyLive(); });
    }

    public void Refresh()
    {
        _stale = !Watched; if (_stale) return;
        if (_period == 0) { ApplyLive(); return; }
        int generation = ++_generation; int days = PeriodDays[_period];
        Task.Run(() => _history.ProgramTotals(days).Select(p => (p, Title: TitleOf(p.Exe, p.Path))).ToList()).ContinueWith(t => { if (t.IsCompletedSuccessfully) _post(() => { if (generation == _generation && _period != 0) ApplyHistory(t.Result); }); }, TaskScheduler.Default);
        ApplyTop();
    }

    void ApplyLive()
    {
        var rows = _live.Select(s => new Row(s.Exe, s.Path, TitleOf(s.Exe, s.Path), s.Upload, s.Download, s.Route, s.DownSpeed + s.UpSpeed, s.DownSpeed, s.Connections, s.Hosts, "")).ToList();
        if (_period == 0) Merge(Items, Filter(rows), true);
        ApplyTop();
    }

    void ApplyTop()
    {
        var rows = _live.Select(s => new Row(s.Exe, s.Path, TitleOf(s.Exe, s.Path), s.Upload, s.Download, s.Route, s.DownSpeed + s.UpSpeed, s.DownSpeed, s.Connections, s.Hosts, "")).ToList();
        Merge(Top, rows.OrderByDescending(r => r.Speed).ThenByDescending(r => r.Up + r.Down).Take(5).ToList(), false, keepOrder: true);
        Raise(nameof(NoTop), nameof(HasTop));
    }

    void ApplyHistory(List<(ProgramTotal P, string Title)> totals)
    {
        var rows = totals.Select(x => new Row(x.P.Exe, x.P.Path, x.Title, x.P.Upload, x.P.Download, x.P.Route, 0, 0, -1, x.P.Hosts, LastText(x.P.LastSeen, x.P.Sessions))).ToList();
        Merge(Items, Filter(rows), true);
    }

    sealed record Row(string Exe, string Path, string Title, long Up, long Down, string Route, double Speed, double DownSpeed, int Conns, IReadOnlyList<(string Host, long Bytes)> Hosts, string Last);

    List<Row> Filter(List<Row> rows)
    {
        IEnumerable<Row> q = rows;
        if (_query.Length > 0) q = q.Where(r => r.Title.Contains(_query, StringComparison.OrdinalIgnoreCase) || r.Exe.Contains(_query, StringComparison.OrdinalIgnoreCase) || r.Hosts.Any(h => h.Host.Contains(_query, StringComparison.OrdinalIgnoreCase)));
        q = _sort switch { 1 => q.OrderByDescending(r => r.Speed).ThenByDescending(r => r.Up + r.Down), 2 => q.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase), _ => q.OrderByDescending(r => r.Up + r.Down) };
        var list = q.ToList();
        long all = Math.Max(1, rows.Sum(r => r.Up + r.Down)), vpn = rows.Where(r => r.Route == "proxy").Sum(r => r.Up + r.Down), direct = rows.Where(r => r.Route == "direct").Sum(r => r.Up + r.Down);
        CountText = Plural(rows.Count); TotalText = FormatBytes(rows.Sum(r => r.Up + r.Down)); ViaVpnText = FormatBytes(vpn); DirectText = FormatBytes(direct);
        SummaryText = rows.Count == 0 ? "" : $"{Plural(rows.Count)} · {TotalText}";
        _shareBase = all; return list;
    }
    long _shareBase = 1;

    /// Updates the list in place: the same program keeps its row (its icon is not loaded again, an open row stays open), new ones are added, gone ones removed, the order follows the sort.
    void Merge(ObservableCollection<ProgramItem> target, List<Row> rows, bool share, bool keepOrder = false)
    {
        var byKey = target.ToDictionary(i => i.Key, StringComparer.OrdinalIgnoreCase); long baseBytes = share ? _shareBase : Math.Max(1, rows.Sum(r => r.Up + r.Down));
        var wanted = new List<ProgramItem>(rows.Count);
        foreach (var r in rows)
        {
            if (!byKey.TryGetValue(r.Exe, out var item)) item = new ProgramItem { Key = r.Exe, Exe = r.Exe, OnRoute = (it, vpn) => RouteProgram?.Invoke(it.Exe, it.Title, vpn) ?? Task.CompletedTask, OnReveal = p => RevealFile?.Invoke(p), OnCopyHost = h => CopyHost?.Invoke(h), OnExpand = LoadCharts };
            item.Path = r.Path; item.Title = r.Title; item.Route = r.Route; item.TotalBytes = r.Up + r.Down;
            item.DownText = FormatBytes(r.Down); item.UpText = FormatBytes(r.Up); item.TotalText = FormatBytes(r.Up + r.Down);
            item.BytesPerSecond = r.Speed; item.SpeedText = r.Conns < 0 ? "" : FormatSpeed(r.DownSpeed);
            double sh = (double)(r.Up + r.Down) / baseBytes; item.Share = sh; item.ShareText = sh >= 0.995 ? "100 %" : sh < 0.01 ? "<1 %" : $"{sh * 100:0} %";
            item.TopHost = r.Hosts.Count > 0 ? r.Hosts[0].Host : ""; item.LastSeen = r.Last; item.Live = r.Conns > 0;
            item.Connections = r.Conns < 0 ? "" : r.Conns == 1 ? "1 соединение" : $"{r.Conns} соедин.";
            item.SetHosts(r.Hosts); wanted.Add(item);
        }
        // remove the gone, then move/insert into the wanted order (few changes per reading: a row moves only when the order really changed)
        for (int i = target.Count - 1; i >= 0; i--) if (!wanted.Contains(target[i])) target.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            int at = target.IndexOf(wanted[i]);
            if (at < 0) target.Insert(i, wanted[i]); else if (at != i) target.Move(at, i);
        }
        if (ReferenceEquals(target, Items)) Raise(nameof(NoItems), nameof(HasItems));
    }

    /// The program's own name from its file (FileDescription), cached; its file name without «.exe» when the file has none or cannot be read.
    static string TitleOf(string exe, string path)
    {
        var key = path.Length > 0 ? path : exe;
        lock (Titles) if (Titles.TryGetValue(key, out var known)) return known;
        string title = "";
        if (path.Length > 0 && OperatingSystem.IsWindows())
            try { var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path); title = (info.FileDescription ?? "").Trim(); if (title.Length == 0) title = (info.ProductName ?? "").Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        if (title.Length == 0 || title.Length > 48) title = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
        if (title == "unknown") title = "Неизвестная программа";
        lock (Titles) Titles[key] = title; return title;
    }

    /// Russian units like the rest of the dashboard («0.1 МБ принято»): Б, КБ, МБ, ГБ, ТБ, one decimal from KB up.
    public static string FormatBytes(long bytes)
    {
        string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ" }; double v = Math.Max(0, bytes); int u = 0; while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{v:0} {units[0]}" : string.Create(CultureInfo.GetCultureInfo("ru-RU"), $"{v:0.#} {units[u]}");
    }
    static string FormatSpeed(double bytesPerSecond) => bytesPerSecond < 1024 ? "—" : FormatBytes((long)bytesPerSecond) + "/с";
    static string Plural(int n) { int m10 = n % 10, m100 = n % 100; var w = m10 == 1 && m100 != 11 ? "программа" : m10 is >= 2 and <= 4 && (m100 < 12 || m100 > 14) ? "программы" : "программ"; return $"{n} {w}"; }
    static string LastText(string iso, int sessions)
    {
        if (!DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)) return "";
        var local = t.ToLocalTime(); var day = local.Date == DateTime.Today ? "сегодня" : local.Date == DateTime.Today.AddDays(-1) ? "вчера" : local.ToString("dd.MM", CultureInfo.InvariantCulture);
        return $"{day} {local:HH:mm} · сессий: {sessions}";
    }
}
