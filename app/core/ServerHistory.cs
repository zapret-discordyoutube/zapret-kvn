using System.Collections.ObjectModel;
using Kvn.Services.Measurements;
namespace Kvn.Core;

/// One point of a chart: the value and whether the check got an answer (a failed check is drawn at the bottom as a red mark, never dropped).
public readonly record struct ChartPoint(double Value, bool Ok, string Label = "");
public sealed record HistoryRow(string Time, string What, string Value, string Route, string Note, bool Ok);

/// What the server's page shows about its measurements (owner 2026-11-30: «the full story and charts», below the cards): three charts and every measurement and connection, newest first; the days older than two weeks are in the list as one line per day.
public sealed class ServerHistoryVM
{
    public IReadOnlyList<ChartPoint> Ping { get; init; } = Array.Empty<ChartPoint>(); public IReadOnlyList<ChartPoint> Speed { get; init; } = Array.Empty<ChartPoint>(); public IReadOnlyList<ChartPoint> Sessions { get; init; } = Array.Empty<ChartPoint>();
    public string PingTitle { get; init; } = ""; public string SpeedTitle { get; init; } = ""; public string SessionsTitle { get; init; } = ""; public string StabilityLine { get; init; } = "";
    public bool HasPing => Ping.Count > 0; public bool HasSpeed => Speed.Count > 0; public bool HasSessions => Sessions.Count > 0; public bool HasAny => Rows.Count > 0; public bool Empty => !HasAny;
    public IReadOnlyList<HistoryRow> Rows { get; init; } = Array.Empty<HistoryRow>(); public int Total { get; init; }

    static string RouteText(string r) => r switch { "direct" => "напрямую", "tunnel" => "изнутри туннеля", "self" => "по соединению с ним", _ => "" };
    static string Min(double seconds) => seconds >= 7200 ? $"{seconds / 3600:0.#} ч" : seconds >= 120 ? $"{seconds / 60:0} мин" : $"{seconds:0} с";
    static string When(long t) => DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime.ToString("dd.MM HH:mm");
    static string Why(string note) => note switch { "user" => "отключили сами", "switched" => "приложение ушло на другой сервер", "lost" => "соединение оборвалось", "exit" => "закрыли приложение", _ => note };

    public static ServerHistoryVM Build(MeasurementBook book, string id)
    {
        var ping = book.History(id, MeasureKind.Ping); var speed = book.History(id, MeasureKind.Speed); var sess = book.History(id, MeasureKind.Session); var rtt = book.History(id, MeasureKind.ToServer);
        var days = new[] { MeasureKind.Ping, MeasureKind.Speed, MeasureKind.Session, MeasureKind.ToServer }.SelectMany(k => book.Days(id, k)).OrderByDescending(d => d.Day).ToList();
        var rows = new List<HistoryRow>();
        foreach (var s in ping.Concat(speed).Concat(sess).Concat(rtt).OrderByDescending(x => x.T))
            rows.Add(s.Kind switch
            {
                MeasureKind.Ping => new HistoryRow(When(s.T), "Пинг", s.Ok ? $"{s.Value:0} мс" : "нет ответа", RouteText(s.Route), s.Ok ? "" : s.Note, s.Ok),
                MeasureKind.Speed => new HistoryRow(When(s.T), "Скорость", s.Ok ? $"{s.Value:0.0} МБ/с" : "нет ответа", RouteText(s.Route), s.Ok ? "" : s.Note, s.Ok),
                MeasureKind.ToServer => new HistoryRow(When(s.T), "До сервера", $"{s.Value:0} мс", "по соединению с ним", "", true),
                _ => new HistoryRow(When(s.T), "Соединение", "держалось " + Min(s.Value), "", Why(s.Note), s.Note is not ("lost" or "dead")),
            });
        foreach (var d in days)
            rows.Add(new HistoryRow(d.Day, d.Kind switch { MeasureKind.Ping => "Пинг", MeasureKind.Speed => "Скорость", MeasureKind.Session => "Соединения", _ => "До сервера" }, d.Kind switch
            {
                MeasureKind.Session => $"{d.N} шт., медиана {Min(d.Median)}",
                MeasureKind.Speed => $"{d.N} изм., от {d.Min:0.0} до {d.Max:0.0} МБ/с, медиана {d.Median:0.0}",
                _ => $"{d.N} изм., от {d.Min:0} до {d.Max:0} мс, медиана {d.Median:0}",
            }, "за день", d.N > d.OkN ? $"без ответа: {d.N - d.OkN}" : "", d.OkN == d.N));
        var st = book.Stability(id); var pingOk = ping.Where(p => p.Ok).Select(p => p.Value).ToList(); var speedOk = speed.Where(p => p.Ok).Select(p => p.Value).ToList();
        string Cap(IReadOnlyList<Sample> list) => list.Count > 200 ? "последние 200" : "";
        return new ServerHistoryVM
        {
            Ping = ping.TakeLast(200).Select(p => new ChartPoint(p.Value, p.Ok, When(p.T))).ToList(), Speed = speed.TakeLast(200).Select(p => new ChartPoint(p.Value, p.Ok, When(p.T))).ToList(), Sessions = sess.Where(x => x.Value > 5).TakeLast(200).Select(p => new ChartPoint(p.Value / 60.0, p.Note is not ("lost" or "dead"), When(p.T))).ToList(),
            PingTitle = pingOk.Count == 0 ? "Пинг" : $"Пинг, мс · лучший {pingOk.Min():0}, последний {ping.Last(p => p.Ok).Value:0}, измерений {ping.Count}", SpeedTitle = speedOk.Count == 0 ? "Скорость" : $"Скорость, МБ/с · лучшая {speedOk.Max():0.0}, последняя {speed.Last(p => p.Ok).Value:0.0}, измерений {speed.Count}",
            SessionsTitle = sess.Count == 0 ? "Соединения" : $"Сколько держалось каждое соединение, мин · всего {sess.Count}",
            StabilityLine = st.Sessions == 0 ? "К этому серверу ещё не подключались: надёжность неизвестна." : $"За неделю соединений: {st.Sessions}, обычно держится {(st.MedianMinutes >= 120 ? $"{st.MedianMinutes / 60:0.#} ч" : $"{st.MedianMinutes:0} мин")}" + (st.Short > 0 ? $", оборвалось быстро: {st.Short}" : ""),
            Rows = rows, Total = book.Count(id),
        };
    }
}
