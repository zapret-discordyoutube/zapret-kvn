using Kvn.Services;
using Kvn.Services.Measurements;
using Kvn.Services.Reports;
namespace Kvn.Core;

/// What the service says about its lines on the server list, and the person's complaint about one of them (owner 2026-12-25).
public sealed partial class MainVM
{
    Timer? _linesTimer; bool _serversShown; ComplaintVM? _complaint;

    void StartLines()
    {
        _reporter.LinesChanged += () => _post(ApplyLines);
        _reporter.ComplaintChanged += (id, state) => _post(() => { _complaint?.Moved(id, state); BreaksMoved(id, state); });
        WindowVisibleChanged += WatchLines;
        // What waits on disk goes as soon as there is a way (owner 2026-12-25): the VPN connected, or the addresses of this PC changed. The change is announced before the network answers, so the look comes a little later.
        _conn.StateChanged += s => { if (s == LinkState.On) _ = _reporter.OnNetwork(); };
        if (!_persist) return; _ = _reporter.RestoreLines();
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (_, _) => _networkTimer.Change(4000, Timeout.Infinite);
    }
    readonly Timer _networkTimer;

    /// The window opened or left the page with the servers.
    public void SetServersShown(bool shown) { if (_serversShown == shown) return; _serversShown = shown; WatchLines(); }

    /// Only while the list is really on the screen: once a minute the marks are put in order (a copy nobody confirmed for half an hour is taken off), and the reporter asks the service when its copy is 10 to 15 minutes old.
    void WatchLines()
    {
        bool on = _serversShown && WindowVisible && _reporter.LinesLive;
        if (!on) { _linesTimer?.Dispose(); _linesTimer = null; return; }
        _linesTimer ??= new Timer(_ => { _ = _reporter.AskLines(); _post(ApplyLines); }, null, 0, 60_000);
    }

    ServerRef? LineOf(string storedId) => _lib.State.Servers.FirstOrDefault(s => s.Id == storedId) is { } stored ? ReportBridge.ServerRefFor(stored, _lib.State.Subscriptions) : null;

    void ApplyLines()
    {
        ShowDrops();
        { var stored = _lib.State.Servers.ToDictionary(s => s.Id); foreach (var row in All) row.Note = stored.TryGetValue(row.StoredId, out var s) ? LineNote.Of(s, _lib.State.Subscriptions) : null; }   // an unchanged list (304) can bring new words
        if (_reporter is not { LinesLive: true }) return; var servers = _lib.State.Servers.ToDictionary(s => s.Id); var subscriptions = _lib.State.Subscriptions;
        LineState? old = null; long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var row in All) { var line = servers.TryGetValue(row.StoredId, out var stored) ? ReportBridge.ServerRefFor(stored, subscriptions) : null; row.Ours = line is not null; row.Service = line is null ? null : _reporter.LineStateOf(line); if (row.Service?.Old(now) == true) old = row.Service; }
        MarksFrom = old is null ? "" : AgeOf(old);
    }
    static string AgeOf(LineState line) => line.Old(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) ? "Отметки серверов: данные от " + LineMark.Moment(line.CheckedAt, DateTimeOffset.Now) : "";
    /// «Отметки серверов: данные от 18:40»: the service was not reached since then; empty = the marks are fresh or there are none.
    string _marksFrom = ""; public string MarksFrom { get => _marksFrom; private set { if (Set(ref _marksFrom, value)) Raise(nameof(HasMarksFrom)); } } public bool HasMarksFrom => _marksFrom.Length > 0;

    public Cmd ComplainCmd => Cmd.Async(async () => { if (Selected is { } s) await ShowComplaint(s); });

    /// «Сообщить о проблеме» of one line: its state and the reasons.
    public async Task ShowComplaint(ServerItem s)
    {
        if (Dialogs is null || !s.Ours) return; _ = _reporter.AskLines();
        var stored = _lib.State.Servers.FirstOrDefault(x => x.Id == s.StoredId); var support = _lib.State.Subscriptions.FirstOrDefault(x => x.Id == stored?.SubscriptionId)?.SupportUrl ?? "";
        var page = _complaint = new ComplaintVM(s, (problem, resource, words) => Complain(s, problem, resource, words), () => ExternalLink.Open(ExternalLink.IsWeb(support) ? support : AboutUsData.Bot.Url));
        try { await Dialogs.Edit("Сообщить о проблеме", page, ""); } finally { if (ReferenceEquals(_complaint, page)) _complaint = null; }
    }

    string? Complain(ServerItem s, string problem, string resource, string words)
    {
        if (_lib.State.Servers.FirstOrDefault(x => x.Id == s.StoredId) is not { } stored || LineOf(s.StoredId) is not { } line) return null;
        // our own last numbers say something about now only for an hour
        double? Fresh(string kind) => Book.LastGood(s.StoredId, kind) is { } last && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - last.T is >= 0 and <= 3600 ? last.Value : null;
        return _reporter.Complain(line, problem, resource, words, s.IsCurrent && _conn.State == LinkState.On, Fresh(MeasureKind.Ping) is { } ping ? (int)Math.Round(ping) : null, Fresh(MeasureKind.Speed) is { } speed ? (int)Math.Min(speed * 8000, 10_000_000) : null, ReportBridge.KeyFingerprintOf(stored));
    }

    /// Screenshot runs only: what the service would say about some rows, and the complaint page in the state asked for.
    public void PreviewLines(bool old = false)
    {
        var shown = Rows.Select(r => r.Server).OfType<ServerItem>().ToList(); long at = DateTimeOffset.UtcNow.AddMinutes(old ? -190 : -3).ToUnixTimeMilliseconds(); foreach (var r in shown) r.Ours = true;
        void Put(int row, params LineMark[] marks) { if (row < shown.Count) shown[row].Service = new LineState(marks, at); }
        var dated = new LineLeaving("Скоро уйдёт", DateTimeOffset.UtcNow.AddDays(3).ToUnixTimeMilliseconds()); if (shown.Count > 6) { shown[2].Service = new LineState(Array.Empty<LineMark>(), at, dated); shown[5].Service = new LineState(new[] { LineMark.Loses }, at, dated); shown[6].Service = new LineState(Array.Empty<LineMark>(), at, new LineLeaving("Скоро уйдёт", null), Known: false); }
        if (shown.Count > 7) shown[7].Note = new LineNote(true, "только российские сайты, YouTube и ChatGPT не откроются", "Для сайтов, которым нужен российский адрес: банки, РЖД, доставка. YouTube, Instagram, ChatGPT и другие сайты, которые не работают в России, здесь не откроются. Для них выберите другую страну.");
        Put(0); Put(1, LineMark.Loses); Put(3, LineMark.Down); Put(4, LineMark.Slow, LineMark.Loses); MarksFrom = shown.Count > 0 && shown[0].Service is { } first ? AgeOf(first) : "";
    }
    public Task PreviewComplaint(ServerItem s, ComplaintState? answer = null, bool resources = false)
    {
        var page = new ComplaintVM(s, (_, _, _) => "shot", () => { }); if (resources) { page.Choices[^1].Cmd.Execute(null); page.Choices[^1].Cmd.Execute(null); }
        if (answer is { } state) { page.Choices[0].Cmd.Execute(null); page.Moved("shot", state); }
        return Dialogs?.Edit("Сообщить о проблеме", page, "") ?? Task.CompletedTask;
    }
}
