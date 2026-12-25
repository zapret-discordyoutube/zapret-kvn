using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Reports;

/// What the service itself says about one of its lines (owner 2026-12-25: every trouble has its own mark), the worst first. The app draws no mark from its own measurements. Same words as Android `LineMark`.
public enum LineMark { Down, Slow, Loses }

public static class LineMarkWords
{
    static readonly (LineMark Mark, string Code, string Word, string Known)[] All = { (LineMark.Down, "down", "Не работает", "сервер не работает"), (LineMark.Slow, "slow", "Замедлен", "сервер замедлен"), (LineMark.Loses, "loses", "Теряет пакеты", "сервер теряет пакеты") };
    public static string Word(this LineMark mark) => All[(int)mark].Word;
    public static string Known(this LineMark mark) => All[(int)mark].Known;
    /// Unknown words are skipped; the worst first whatever the order of the answer.
    public static IReadOnlyList<LineMark> Read(IEnumerable<string> codes) { var set = codes.ToHashSet(); return All.Where(x => set.Contains(x.Code)).Select(x => x.Mark).ToList(); }
}

/// The marks of one line; an empty list is «Хорошо». `CheckedAt` (Unix ms): when the service last confirmed them.
public sealed record LineState(IReadOnlyList<LineMark> Marks, long CheckedAt);

/// The copy of `GET /v1/lines` of the report intake (contract of c_xfrbtpryge, 2026-12-25): `{"v":1,"lines":[{"server_id","product","via"?,"marks":[…]}]}`. Asked only while the server list is on the screen, with `If-None-Match`. Nothing about
/// the person is sent. A line the answer does not name, and every line after `StaleMs` without an answer, has no mark at all: an old trouble is never shown as today's.
public sealed class LineMarksBook
{
    public const string Path = "/v1/lines"; public const long StaleMs = 30 * 60_000;
    /// How long the copy is good enough while the list stays on the screen: 10 minutes, plus up to 5 so that programs do not ask together.
    public const long AskAgainMs = 10 * 60_000, AskSpreadMs = 5 * 60_000; public const int MaxBytes = 512 * 1024;

    readonly object _gate = new(); Dictionary<ServerRef, IReadOnlyList<LineMark>> _lines = new(); long _checkedAt;
    /// For `If-None-Match`; null = ask for the whole answer.
    public string? Etag { get; private set; }

    /// One answer; `status` null = nobody answered. True when what the list shows may have changed.
    public bool OnReply(int? status, string? body, string? etag, long now)
    {
        lock (_gate)
            switch (status)
            {
                case 200: if (Parse(body) is not { } parsed) return false; _lines = parsed; _checkedAt = now; Etag = string.IsNullOrWhiteSpace(etag) ? null : etag; return true;
                case 304: if (_checkedAt == 0) { Etag = null; return false; } _checkedAt = now; return true;
                case 503: bool had = _lines.Count > 0; _lines = new(); _checkedAt = 0; Etag = null; return had;   // the service does not know now: a kept etag would bring a 304 with nothing to show
                default: return false;
            }
    }

    /// null = nothing is said about this line now.
    public LineState? StateOf(ServerRef line, long now) { lock (_gate) return _checkedAt == 0 || now - _checkedAt > StaleMs || !_lines.TryGetValue(line, out var marks) ? null : new LineState(marks, _checkedAt); }

    /// null = not this contract; a malformed line and an unknown mark are skipped.
    public static Dictionary<ServerRef, IReadOnlyList<LineMark>>? Parse(string? body)
    {
        JsonNode? root; try { root = JsonNode.Parse(body ?? ""); } catch (JsonException) { return null; }
        if (root is not JsonObject o || o["lines"] is not JsonArray list || o["v"]?.ToString() != "1") return null;
        static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        var result = new Dictionary<ServerRef, IReadOnlyList<LineMark>>();
        foreach (var item in list)
            if (item is JsonObject e && Text(e["server_id"]) is { } id && ReportContract.IsServerId(id) && Text(e["product"]) is { } product && ReportContract.IsProduct(product) && (Text(e["via"]) ?? "") is var via && (via.Length == 0 || ReportContract.IsRelayKey(via)) && e["marks"] is JsonArray marks)
                result[new ServerRef(id, product, via)] = LineMarkWords.Read(marks.Select(Text).OfType<string>());
        return result;
    }
}
