using Kvn.Services;
using Kvn.Services.Reports;
namespace Kvn.Core;

/// One line of the lists of breaks.
public sealed record BreakRow(string When, string Length, string Server, string End, string Kind);

/// The person's own history of breaks (`BreakHistory`, owner 2026-12-31): what the core saw, a server the program left because it was silent, a computer without a network. On this device only.
public sealed partial class MainVM
{
    BreakHistory _breaks = null!; DateTime? _noNetworkFrom;
    public BreakHistory Breaks => _breaks;

    void InitBreaks()
    {
        _breaks = new BreakHistory(Path.Combine(_paths.DataDirectory, "breaks.json"));
        _sup.LeftSilent += (from, to, since) => _breaks.Add(new(since.ToLocalTime(), (DateTime.UtcNow - since).TotalSeconds, from.Id, ServerNaming.WithoutFlag(from.Name), BreakEnd.OtherServer, ServerNaming.WithoutFlag(to.Name)));
        _sup.NetworkLostChanged += (lost, _) =>
        {
            if (lost) { _noNetworkFrom ??= DateTime.Now; return; }
            if (_noNetworkFrom is { } at && _conn.Current is { } line) _breaks.Add(new(at, (DateTime.Now - at).TotalSeconds, line.Id, ServerNaming.WithoutFlag(line.Name), BreakEnd.OwnNetwork)); _noNetworkFrom = null;
        };
    }

    void NoteBreaks(StoredServer line, LinePauses? said)
    {
        if (said is null) return; _breaks.AddDay(DateTime.Now, said.Step[0], said.WatchedSec);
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
    int _historyTab; public int HistoryTab { get => _historyTab; set { if (Set(ref _historyTab, value)) { Raise(nameof(HistoryShowsTraffic), nameof(HistoryShowsBreaks)); if (value == 1) RefreshBreaks(); } } }
    public bool HistoryShowsTraffic => _historyTab == 0; public bool HistoryShowsBreaks => _historyTab == 1; public static readonly string[] HistoryTabNames = { "Трафик", "Обрывы связи" }; public string[] HistoryTabs => HistoryTabNames;
    public IReadOnlyList<BreakRow> BreakRows { get; private set; } = Array.Empty<BreakRow>(); public object BreakDays { get; private set; } = Array.Empty<BreakDay>();
    public string BreaksTotal { get; private set; } = "0"; public string BreaksLongest { get; private set; } = "—"; public string BreaksMost { get; private set; } = "—"; public string BreaksOwn { get; private set; } = "—"; public string BreaksNote { get; private set; } = ""; public bool NoBreaks => BreakRows.Count == 0; public bool AnyBreaks => !NoBreaks;
    public void RefreshBreaks()
    {
        var today = DateTime.Now.Date; var from = today.AddDays(1 - BreakHistory.Days); var all = _breaks.Since(from); BreakRows = all.Take(200).Select(Row).ToList(); BreaksTotal = all.Count.ToString(); BreaksLongest = all.Count == 0 ? "—" : LengthText(all.Max(b => b.Seconds));
        var most = all.GroupBy(b => b.Server).OrderByDescending(g => g.Count()).FirstOrDefault(); BreaksMost = most is null ? "—" : $"{most.Key} — {most.Count()} из {all.Count}"; BreaksOwn = all.Count == 0 ? "—" : $"{all.Count(b => b.End == BreakEnd.OwnNetwork)} из {all.Count}";
        BreaksNote = $"Здесь обрывы от 5 секунд. Пауз на 2–5 секунд за 30 дней: {_breaks.ShortSince(from)}. История хранится только на этом компьютере."; BreakDays = Enumerable.Range(0, BreakHistory.Days).Select(i => from.AddDays(i)).Select(d => new BreakDay(d, all.Count(b => b.At.Date == d))).ToList();
        Raise(nameof(BreakRows), nameof(BreakDays), nameof(BreaksTotal), nameof(BreaksLongest), nameof(BreaksMost), nameof(BreaksOwn), nameof(BreaksNote), nameof(NoBreaks), nameof(AnyBreaks));
    }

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
        var name = ServerNaming.WithoutFlag(s.Name); var now = DateTime.Now; foreach (var (hours, seconds, end, to) in new[] { (3.2, 80.0, BreakEnd.OtherServer, "Playfindep"), (4.4, 7, BreakEnd.CameBack, ""), (25, 12, BreakEnd.CameBack, ""), (25.1, 41, BreakEnd.OwnNetwork, ""), (60, 5, BreakEnd.Unknown, ""), (200, 9, BreakEnd.CameBack, ""), (420, 16, BreakEnd.CameBack, "") }) _breaks.Add(new(now.AddHours(-hours), seconds, s.StoredId, name, end, to));
        _breaks.AddDay(now, 11, 9000); s.Ours = true; s.Service = new LineState(Array.Empty<LineMark>(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Quality: new LineQuality("fair", DateTimeOffset.UtcNow.AddMinutes(-3).ToUnixTimeMilliseconds(), 7, 24, 48, 0.2, 310, "good")); HistoryTab = 1; RefreshBreaks();
    }
}
