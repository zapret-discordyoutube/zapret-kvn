using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Reports;

/// What the service itself says about one of its lines (owner 2026-12-25: every trouble has its own mark). The app draws no mark from its own measurements. The words come with the answer (`words`, since 2026-12-25), ours are the spare ones; `Known` stands in «Мы уже знаем: …».
/// Same rules as Android `LineMark`.
public sealed record LineMark(string Code, string Word, string Known)
{
    public static readonly LineMark Down = new("down", "Не работает", "сервер не работает"), Slow = new("slow", "Замедлен", "сервер замедлен"), Loses = new("loses", "Теряет пакеты", "сервер теряет пакеты");
    static readonly LineMark[] Ours = { Down, Slow, Loses };

    /// The mark of a code with the word of the service, else with ours; null = nobody has a word for it, nothing is shown.
    public static LineMark? Of(string code, string? said)
    {
        var ours = Ours.FirstOrDefault(m => m.Code == code); var word = said?.Trim(); if (word is not { Length: > 0 and <= 40 } || word.Any(char.IsControl)) return ours;
        return word == ours?.Word ? ours : new LineMark(code, word, word.ToLowerInvariant());
    }

    /// «18:40», and «24.12, 18:40» when it was not today.
    public static string Moment(long at, DateTimeOffset now) { var then = DateTimeOffset.FromUnixTimeMilliseconds(at).ToOffset(now.Offset); return then.ToString(then.Date == now.Date ? "HH:mm" : "dd.MM, HH:mm", System.Globalization.CultureInfo.InvariantCulture); }
}

/// The marks of one line; an empty list is «Хорошо». `CheckedAt` (Unix ms): when the service last confirmed them.
public sealed record LineState(IReadOnlyList<LineMark> Marks, long CheckedAt)
{
    /// The service was not reached for a while: the screen says from when the marks are («данные от 18:40»).
    public bool Old(long now) => now - CheckedAt > LineMarksBook.FreshMs;
}

/// The copy of `GET /v1/lines` of the report intake (contract of c_xfrbtpryge, 2026-12-25): `{"v":1,"lines":[{"server_id","product","via"?,"marks":[…]}]}`. Asked only while the server list is on the screen, with `If-None-Match`. Nothing about
/// the person is sent. A line the answer does not name has no mark. Without an answer the last marks stay for a day and say from when they are (owner 2026-12-25), also after a restart: they are kept in `file`.
public sealed class LineMarksBook(string? file = null)
{
    public const string Path = "/v1/lines";
    /// Marks older than `StaleMs` are not shown at all; up to `FreshMs` they are today's and need no word about their time.
    public const long StaleMs = 24 * 60 * 60_000, FreshMs = 30 * 60_000;
    /// The same marks beside the feed of names (c_xfrbtpryge, 2026-12-25): the gist, then the entry page on Google.
    public static readonly string[] Copies = { "https://gist.githubusercontent.com/fuckyourkn/ecb9b6a03f53bddcdd47023ebc12d4f9/raw/lines.json", IngestHosts.Feeds[0].Replace("format=json", "format=lines") };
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
                case 200: if (Parse(body) is not { } parsed) return false; _lines = parsed; _checkedAt = now; Etag = string.IsNullOrWhiteSpace(etag) ? null : etag; Keep(body); return true;
                case 304: if (_checkedAt == 0) { Etag = null; return false; } _checkedAt = now; Keep(null); return true;
                case 503: bool had = _lines.Count > 0; _lines = new(); _checkedAt = 0; Etag = null; try { if (file is not null) File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } return had;   // the service does not know now: a kept etag would bring a 304 with nothing to show
                default: return false;
            }
    }

    /// The public copy (`Copies`), read when no name of the intake answered: `{"v":1,"at":"…Z","gz":"…"}`, inside `gz` the very body of `/v1/lines`. True when it is newer than what we have. An answer of the intake itself always wins over it.
    public bool OnCopy(string? text, long now)
    {
        if (ReadCopy(text) is not { } copy) return false;
        lock (_gate) { if (copy.At <= _checkedAt || now - copy.At > StaleMs || Parse(copy.Body) is not { } parsed) return false; _lines = parsed; _checkedAt = Math.Min(copy.At, now); Etag = null; Keep(copy.Body); return true; }
    }

    /// When the copy was last true, and the body of `/v1/lines`; null = not this contract (the entry page may answer with its HTML).
    public static (long At, string Body)? ReadCopy(string? text)
    {
        try
        {
            if (JsonNode.Parse(text ?? "") is not JsonObject o || o["v"]?.ToString() != "1" || o["gz"]?.ToString() is not { } packed || o["at"]?.ToString() is not { } said) return null;
            using var unpack = new System.IO.Compression.GZipStream(new MemoryStream(Convert.FromBase64String(packed)), System.IO.Compression.CompressionMode.Decompress); var all = new MemoryStream(); var buffer = new byte[8192]; int n;
            while ((n = unpack.Read(buffer)) > 0) { all.Write(buffer, 0, n); if (all.Length > MaxBytes) return null; }
            return (DateTimeOffset.Parse(said, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds(), System.Text.Encoding.UTF8.GetString(all.ToArray()));
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidDataException or IOException) { return null; }
    }

    sealed record Kept(long At, string? Etag, string Body); string? _body;
    /// `body` null = the same marks were confirmed.
    void Keep(string? body)
    {
        if (file is null || (body ?? _body) is not { } text) return; _body = text;
        try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!); var temp = file + ".tmp"; File.WriteAllText(temp, JsonSerializer.Serialize(new Kept(_checkedAt, Etag, text))); File.Move(temp, file, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    /// The marks of the last run; read once, away from the window thread. True when there is something to show.
    public bool Restore()
    {
        lock (_gate)
        {
            if (_checkedAt != 0 || file is null) return false;
            try { if (!File.Exists(file) || JsonSerializer.Deserialize<Kept>(File.ReadAllText(file)) is not { Body: not null, At: > 0 } kept || Parse(kept.Body) is not { } parsed) return false; _lines = parsed; _checkedAt = kept.At; Etag = kept.Etag; _body = kept.Body; return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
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
        var words = o["words"] as JsonObject; LineMark? Mark(string code) => LineMark.Of(code, Text((words?[code] as JsonObject)?["ru"]));
        var result = new Dictionary<ServerRef, IReadOnlyList<LineMark>>();   // the service sorts the marks, the worst first
        foreach (var item in list)
            if (item is JsonObject e && Text(e["server_id"]) is { } id && ReportContract.IsServerId(id) && Text(e["product"]) is { } product && ReportContract.IsProduct(product) && (Text(e["via"]) ?? "") is var via && (via.Length == 0 || ReportContract.IsRelayKey(via)) && e["marks"] is JsonArray marks)
                result[new ServerRef(id, product, via)] = marks.Select(Text).OfType<string>().Distinct().Select(Mark).OfType<LineMark>().ToList();
        return result;
    }
}
