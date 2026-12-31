using Kvn.Services;
using Kvn.Services.Reports;
namespace Kvn.Core;

/// One line of the lists of breaks.
public sealed record BreakRow(string When, string Length, string Server, string End, string Kind);

/// The person's own history of breaks (`BreakHistory`, owner 2026-12-31): what the core saw, a server the program left because it was silent, a computer without a network. On this device until the person sends it by the button.
public sealed partial class MainVM
{
    BreakHistory _breaks = null!; DateTime? _noNetworkFrom;
    public BreakHistory Breaks => _breaks;

    void InitBreaks()
    {
        _breaks = new BreakHistory(Path.Combine(_paths.DataDirectory, "breaks.json")); SendBreaksCmd = new Cmd(SendBreaks);
        // the page can stay on this tab for days: a new break is shown at once and may be sent again
        _breaks.Changed += () => _post(() => { if (_breaksSent.Values.All(s => s is ComplaintState.Accepted or ComplaintState.Refused)) _breaksSent.Clear(); if (_historyTab == 1) RefreshBreaks(); });
        _sup.LeftSilent += (from, to, since) => _breaks.Add(new(since.ToLocalTime(), (DateTime.UtcNow - since).TotalSeconds, from.Id, ServerNaming.WithoutFlag(from.Name), BreakEnd.OtherServer, ServerNaming.WithoutFlag(to.Name)));
        _sup.NetworkLostChanged += (lost, _) =>
        {
            if (lost) { _noNetworkFrom ??= DateTime.Now; return; }
            if (_noNetworkFrom is { } at && _conn.Current is { } line) _breaks.Add(new(at, (DateTime.Now - at).TotalSeconds, line.Id, ServerNaming.WithoutFlag(line.Name), BreakEnd.OwnNetwork)); _noNetworkFrom = null;
        };
    }

    void NoteBreaks(StoredServer line, LinePauses? said)
    {
        if (said is null) return; _breaks.AddDay(DateTime.Now, said.Step[0], said.WatchedSec, line.Id);
        foreach (var b in said.Breaks) _breaks.Add(new(DateTimeOffset.FromUnixTimeMilliseconds(b.FromMs).LocalDateTime, b.LongMs / 1000.0, line.Id, ServerNaming.WithoutFlag(line.Name), EndOf(b)));
    }
    /// The network of the person is named only with a proof: the programs past the VPN asked and got nothing either.
    public static BreakEnd EndOf(SeenBreak b) => b.Beside < 0 ? BreakEnd.OwnNetwork : b.Broken ? BreakEnd.Unknown : BreakEnd.CameBack;

    public static string EndText(LineBreak b) => b.End switch
    {
        BreakEnd.CameBack => "Восстановилось само", BreakEnd.OtherServer => $"Перешли на «{b.To}»", BreakEnd.OwnNetwork => "Пропал ваш интернет", BreakEnd.Reconnected => "Программа переподключилась", BreakEnd.SwitchedOff => "VPN выключен", _ => "Причина неизвестна",
    };
    public static string LengthText(double seconds) => seconds < 90 ? $"{seconds:0} с" : seconds < 5400 ? $"{seconds / 60:0} мин" : $"{seconds / 3600:0.#} ч";

    static BreakRow Row(LineBreak b) => new(b.At.ToString("dd.MM, HH:mm", System.Globalization.CultureInfo.InvariantCulture), LengthText(b.Seconds), b.Server, EndText(b), b.End switch { BreakEnd.CameBack => "good", BreakEnd.OtherServer => "mid", _ => "none" });

    // ---- «История» → «Обрывы связи» ----
    int _historyTab; public int HistoryTab { get => _historyTab; set { if (Set(ref _historyTab, value)) { Raise(nameof(HistoryShowsTraffic), nameof(HistoryShowsBreaks)); if (value == 1) { _allBreaks = false; RefreshBreaks(); } } } }
    public bool HistoryShowsTraffic => _historyTab == 0; public bool HistoryShowsBreaks => _historyTab == 1; public static readonly string[] HistoryTabNames = { "Трафик", "Обрывы связи" }; public string[] HistoryTabs => HistoryTabNames;
    public IReadOnlyList<BreakRow> BreakRows { get; private set; } = Array.Empty<BreakRow>(); public object BreakDays { get; private set; } = Array.Empty<BreakDay>();
    public string BreaksTotal { get; private set; } = "0"; public string BreaksLongest { get; private set; } = "—"; public string BreaksMost { get; private set; } = "—"; public string BreaksOwn { get; private set; } = "—"; public string BreaksNote { get; private set; } = ""; public bool NoBreaks => BreakRows.Count == 0; public bool AnyBreaks => !NoBreaks;
    /// The last ten first: with a long list «Отправить в поддержку» would lie a hundred rows below.
    const int FewBreaks = 10; bool _allBreaks; public string MoreBreaks { get; private set; } = ""; public bool HasMoreBreaks => MoreBreaks.Length > 0; public Cmd MoreBreaksCmd => new(() => { _allBreaks = true; RefreshBreaks(); });
    public void RefreshBreaks()
    {
        var today = DateTime.Now.Date; var from = today.AddDays(1 - BreakHistory.Days); var all = _breaks.Since(from); BreakRows = all.Take(_allBreaks ? 200 : FewBreaks).Select(Row).ToList(); MoreBreaks = _allBreaks || all.Count <= FewBreaks ? "" : $"Показать все ({Math.Min(all.Count, 200)})"; BreaksTotal = all.Count.ToString(); BreaksLongest = all.Count == 0 ? "—" : LengthText(all.Max(b => b.Seconds));
        var most = all.GroupBy(b => b.Server).OrderByDescending(g => g.Count()).FirstOrDefault(); BreaksMost = most is null ? "—" : $"{most.Key} — {most.Count()} из {all.Count}"; BreaksOwn = all.Count == 0 ? "—" : $"{all.Count(b => b.End == BreakEnd.OwnNetwork)} из {all.Count}";
        BreaksNote = $"Здесь обрывы от 5 секунд. Пауз на 2–5 секунд за 30 дней: {_breaks.ShortSince(from)}. История хранится на этом компьютере."; BreakDays = Enumerable.Range(0, BreakHistory.Days).Select(i => from.AddDays(i)).Select(d => new BreakDay(d, all.Count(b => b.At.Date == d))).ToList();
        _breakLines = BreaksToSend(_breaks, DateTime.Now, _previewLine ?? OurLine); RaiseSending();
        Raise(nameof(MoreBreaks), nameof(HasMoreBreaks), nameof(BreakRows), nameof(BreakDays), nameof(BreaksTotal), nameof(BreaksLongest), nameof(BreaksMost), nameof(BreaksOwn), nameof(BreaksNote), nameof(NoBreaks), nameof(AnyBreaks));
    }

    // ---- «Отправить в поддержку» ----
    readonly Dictionary<string, ComplaintState> _breaksSent = new(); IReadOnlyList<BreaksOfLine> _breakLines = Array.Empty<BreaksOfLine>(); Func<string, (ServerRef Line, bool Connected, string KeyFp)?>? _previewLine; public Cmd SendBreaksCmd { get; private set; } = null!;
    /// No break on a line of our service = there is nobody to send it to.
    public bool CanSendBreaks => _breaksSent.Count == 0 && _breakLines.Count > 0; public bool BreaksWereSent => _breaksSent.Count > 0;
    public string BreaksAnswer => SentText(_breaksSent.Values).Title; public string BreaksAnswerText => SentText(_breaksSent.Values).Text; public string BreaksAnswerKind => SentText(_breaksSent.Values).Kind;
    void RaiseSending() => Raise(nameof(CanSendBreaks), nameof(BreaksWereSent), nameof(BreaksAnswer), nameof(BreaksAnswerText), nameof(BreaksAnswerKind));

    void SendBreaks()
    {
        if (!CanSendBreaks) return; var ids = _reporter.SendBreaks(_breakLines); foreach (var id in ids) _breaksSent[id] = ComplaintState.Sending; if (ids.Count == 0) _breaksSent[""] = ComplaintState.Refused; RaiseSending();
    }
    void BreaksMoved(string id, ComplaintState state) { if (!_breaksSent.ContainsKey(id)) return; _breaksSent[id] = state; RaiseSending(); }

    (ServerRef Line, bool Connected, string KeyFp)? OurLine(string storedId) => _lib.State.Servers.FirstOrDefault(s => s.Id == storedId) is { } stored && LineOf(storedId) is { } line ? (line, _conn.State == LinkState.On && _conn.Current?.Id == storedId, ReportBridge.KeyFingerprintOf(stored)) : null;

    /// For each line of ours its breaks of 30 days, the lines with the most of them first. A line where only the network of the person was missing is left out: a complaint about it would not be true. The same rules as Android `breaksToSend`.
    public static IReadOnlyList<BreaksOfLine> BreaksToSend(BreakHistory history, DateTime now, Func<string, (ServerRef Line, bool Connected, string KeyFp)?> ours)
    {
        var from = now.AddDays(-BreakHistory.Days); var lines = new List<BreaksOfLine>();
        foreach (var g in history.Since(from).GroupBy(b => b.ServerId).Where(g => g.Any(b => b.End != BreakEnd.OwnNetwork)).OrderByDescending(g => g.Count()))
        {
            if (lines.Count == LinesSent) break; if (ours(g.Key) is not { } line) continue;
            lines.Add(new(line.Line, g.Take(ComplaintRecord.MaxBreaks).Select(b => new ComplaintBreak(new DateTimeOffset(b.At).ToUnixTimeMilliseconds(), Math.Clamp((int)Math.Round(b.Seconds), 5, 86_400), ComplaintBreak.EndOf(b.End))).ToList(), history.ShortOf(from, g.Key), line.Connected, line.KeyFp));
        }
        return lines;
    }
    /// A person with a long list of servers sends the worst of them, not a hundred complaints.
    const int LinesSent = 10;

    /// Several complaints, one answer: the worst news that asks something of the person comes first.
    public static (string Title, string Text, string Kind) SentText(IReadOnlyCollection<ComplaintState> states) =>
        states.Count == 0 ? ("", "", "none") : states.Contains(ComplaintState.Sending) ? ("Отправляем…", "", "none") : states.All(s => s == ComplaintState.Refused) ? ("Отправить не получилось", "Напишите об этом в поддержку", "bad")
        : states.Contains(ComplaintState.Waiting) ? ("Отправим, когда появится связь", "История сохранена на этом компьютере", "mid") : ("История отправлена", "Сверим её со своими проверками этих серверов", "good");

    // ---- the page of a server ----
    /// «Качество сервера» in the words of the person. People are told, not breaks an hour: «1,4 в час» reads as «mine breaks every hour».
    public static (string Word, string Kind, IReadOnlyList<KV> Rows, string From) QualityOf(LineQuality? q, long now)
    {
        if (q is null || !q.Fresh(now)) return ("Нет свежих данных", "none", Array.Empty<KV>(), ""); var ru = System.Globalization.CultureInfo.GetCultureInfo("ru-RU"); var rows = new List<KV>(); long minutes = Math.Max(0, (now - q.At) / 60_000);
        if (q.PeoplePct is { } people) rows.Add(new(q.PeopleHours is null or 24 ? "За сутки обрыв был" : $"За {q.PeopleHours} ч обрыв был", people == 0 ? "ни у кого" : $"у {people} из 100"));
        if (q.DelayMs is { } delay) rows.Add(new("Задержка", $"{delay} мс")); if (q.LossPct is { } loss) rows.Add(new("Потери", loss.ToString("0.#", ru) + " %")); if (q.SpeedMbit is { } speed) rows.Add(new("Скорость сервера", $"{speed} Мбит/с"));
        if (q.Video.Length > 0) rows.Add(new("Видео", q.Video switch { "good" => "идёт без остановок", "fair" => "иногда останавливается", _ => "часто останавливается" }));
        return (q.Level switch { "good" => "Хорошее", "fair" => "Среднее", _ => "Плохое" }, q.Level switch { "good" => "good", "fair" => "mid", _ => "bad" }, rows, minutes < 1 ? "По данным сервиса, только что" : $"По данным сервиса, {minutes} мин назад");
    }
    static string Times(int n) => (n % 100 is >= 11 and <= 14 ? 5 : n % 10) switch { 1 => $"{n} обрыв", 2 or 3 or 4 => $"{n} обрыва", _ => $"{n} обрывов" };
    (string Title, IReadOnlyList<KV> Rows, IReadOnlyList<BreakRow> Last) OwnBreaksOf(string serverId)
    {
        var week = _breaks.Since(DateTime.Now.Date.AddDays(-6), serverId); if (week.Count == 0) return ("За 7 дней обрывов не было", Array.Empty<KV>(), Array.Empty<BreakRow>()); var longest = week.MaxBy(b => b.Seconds)!;
        return ($"{Times(week.Count)} за 7 дней", new KV[] { new("Самый долгий", $"{LengthText(longest.Seconds)}, {longest.At:dd.MM} в {longest.At:HH:mm}"), new("Из-за вашего интернета", $"{week.Count(b => b.End == BreakEnd.OwnNetwork)} из {week.Count}") }, week.Take(5).Select(Row).ToList());
    }

    /// Picture runs only: the breaks of the probe of 2026-12-31 and a word of the service, on the server that is shown.
    public void PreviewBreaks(ServerItem s)
    {
        var file = Path.Combine(Path.GetTempPath(), "kvn-shot-breaks.json"); File.Delete(file); _breaks = new BreakHistory(file);   // every run of pictures begins with the same history
        var name = ServerNaming.WithoutFlag(s.Name); var now = DateTime.Now; foreach (var (hours, seconds, end, to) in new[] { (3.2, 80.0, BreakEnd.OtherServer, "Playfindep"), (4.4, 7, BreakEnd.CameBack, ""), (25, 12, BreakEnd.CameBack, ""), (25.1, 41, BreakEnd.OwnNetwork, ""), (60, 5, BreakEnd.Unknown, ""), (200, 9, BreakEnd.CameBack, ""), (420, 16, BreakEnd.CameBack, "") }) _breaks.Add(new(now.AddHours(-hours), seconds, s.StoredId, name, end, to));
        _breaks.AddDay(now, 11, 9000, s.StoredId); s.Ours = true; s.Service = new LineState(Array.Empty<LineMark>(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Quality: new LineQuality("fair", DateTimeOffset.UtcNow.AddMinutes(-3).ToUnixTimeMilliseconds(), 7, 24, 48, 0.2, 310, "good")); _previewLine = _ => (new ServerRef("shot", "naive", ""), true, ""); HistoryTab = 1; RefreshBreaks();
    }
    public void PreviewManyBreaks() { for (int i = 0; i < 40; i++) _breaks.Add(new(DateTime.Now.AddHours(-30 - 5 * i), 6 + i % 9, _breaks.Since(DateTime.MinValue)[0].ServerId, _breaks.Since(DateTime.MinValue)[0].Server, BreakEnd.CameBack)); RefreshBreaks(); }
    public void PreviewBreaksSent(ComplaintState state) { _breaksSent["shot"] = state; RaiseSending(); }
}
