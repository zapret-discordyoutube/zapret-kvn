using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Reports;

/// One break of the person's own history as it goes with a complaint: no name of a server, a site or a program. `End` is a word of the contract.
public sealed record ComplaintBreak(long AtMs, int Seconds, string End)
{
    static readonly string[] Ends = { "back", "other_server", "own_network", "reconnected", "off", "unknown" };
    public static string EndOf(BreakEnd end) => end switch { BreakEnd.CameBack => "back", BreakEnd.OtherServer => "other_server", BreakEnd.OwnNetwork => "own_network", BreakEnd.Reconnected => "reconnected", BreakEnd.SwitchedOff => "off", _ => "unknown" };
    public bool Valid => AtMs > 0 && Seconds is >= 5 and <= 86_400 && Ends.Contains(End);
}

/// What the person had on one line, for «Отправить в поддержку»; `Connected`: through it right now.
public sealed record BreaksOfLine(ServerRef Line, IReadOnlyList<ComplaintBreak> Breaks, int? ShortPauses, bool Connected, string KeyFp);

/// The person's own complaint about one of our lines; the words are the owner's (2026-12-25). Contract `complaint` schema 1 (c_xfrbtpryge); with `Breaks` it is schema 2 (c_m0ioo1n8ee, live since 2027-01-01 00:08 MSK): the history the person sent by «Отправить в поддержку», newest first. `Words` is only what the person typed for «Другое», cleaned by `CleanWords`: a control or an invisible character makes
/// the intake refuse the whole batch. Kept on disk until it is sent. Same rules as Android `Complaint.kt`. `Connected`: through this very line at the minute of the complaint; `PingMs`, `SpeedKbit`: the PC's own last measurements, not older than an hour.
public sealed record ComplaintRecord(string ReportId, ServerRef Line, long ObservedAtMs, string Problem, string Resource, string Words, bool Connected, int? PingMs, int? SpeedKbit, string KeyFp, string NetworkType, string AppVersion, string NetworkToken = "", IReadOnlyList<ComplaintBreak>? Breaks = null, int? ShortPauses = null) : ILineFactRecord
{
    public const string KindName = "complaint", ResourceProblem = "resource", OtherResource = "other"; public const int Schema = 1, SchemaWithBreaks = 2, MaxWords = 100, MaxBreaks = 50;
    public static readonly (string Code, string Word)[] Problems = { ("not_working", "Не работает"), ("not_connecting", "Не подключается"), ("slow", "Работает медленно"), ("losing", "Теряет соединение"), (ResourceProblem, "Не работает на определённых ресурсах") };
    public static readonly (string Code, string Word)[] Resources = { ("youtube", "YouTube"), ("telegram", "Telegram"), ("ai", "Искусственный интеллект"), (OtherResource, "Другое") };
    static readonly string[] NetworkTypes = { "wifi", "cellular", "ethernet", "other" };
    public string Kind => KindName;

    public bool IsValid => ReportId.Length == 32 && Problems.Any(p => p.Code == Problem) && (Problem == ResourceProblem ? Resources.Any(r => r.Code == Resource) : Resource.Length == 0)
        && (Words.Length == 0 || Resource == OtherResource && Words == CleanWords(Words)) && PingMs is null or > 0 && SpeedKbit is null or > 0 && (NetworkType.Length == 0 || NetworkTypes.Contains(NetworkType))
        && (Breaks is null || Breaks.Count <= MaxBreaks && Breaks.All(b => b is { Valid: true })) && (ShortPauses is null || Breaks is not null && ShortPauses is >= 0 and <= 100_000);

    public JsonObject Json(string installId, string appName, string platform, string sentVia, long clockOffsetMs = 0)
    {
        var item = new JsonObject
        {
            ["kind"] = KindName, ["schema"] = Breaks is null ? Schema : SchemaWithBreaks, ["install_id"] = installId, ["report_id"] = ReportId, ["app"] = new JsonObject { ["name"] = appName, ["version"] = AppVersion, ["platform"] = platform }, ["sent_via"] = sentVia,
            ["complained_at"] = ReportContract.IsoUtc(ObservedAtMs + clockOffsetMs), ["server_id"] = Line.ServerId, ["product"] = Line.Product, ["problem"] = Problem, ["connected"] = Connected,
        };
        if (Line.Via.Length > 0) item["via"] = Line.Via; if (Resource.Length > 0) item["resource"] = Resource; if (Words.Length > 0) item["words"] = Words; if (PingMs is { } p) item["ping_ms"] = p; if (SpeedKbit is { } s) item["speed_kbit"] = s;
        if (NetworkToken.Length > 0) item["network_token"] = NetworkToken; if (KeyFp.Length > 0) item["key_fp"] = KeyFp; if (NetworkType.Length > 0) item["network_type"] = NetworkType;
        if (Breaks is { } all) item["breaks"] = new JsonArray(all.Select(b => (JsonNode?)new JsonObject { ["at"] = ReportContract.IsoUtc(b.AtMs + clockOffsetMs), ["s"] = b.Seconds, ["end"] = b.End }).ToArray()); if (ShortPauses is { } brief) item["short_30d"] = brief; return item;
    }

    /// One row of the queue file; anything unreadable is dropped: a broken row must not hold the queue.
    public string Stored() => JsonSerializer.Serialize(this);
    public static ComplaintRecord? Restore(string row) { try { return JsonSerializer.Deserialize<ComplaintRecord>(row) is { Line: not null, Words: not null, Resource: not null, KeyFp: not null, NetworkType: not null, NetworkToken: not null, ReportId: not null } r && r.IsValid ? r : null; } catch (JsonException) { return null; } }

    /// One line of at most `MaxWords` characters without control and invisible ones (the joiner of composed emoji too); "" = nothing was typed.
    public static string CleanWords(string typed)
    {
        var kept = new StringBuilder();
        foreach (var rune in typed.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.SpaceSeparator) { if (kept.Length > 0 && kept[^1] != ' ') kept.Append(' '); continue; }
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate || rune == Rune.ReplacementChar) continue;
            kept.Append(rune.ToString());
        }
        return string.Concat(kept.ToString().Trim().EnumerateRunes().Take(MaxWords).Select(r => r.ToString())).Trim();
    }
}

/// Where one complaint is now; what the person reads after the button.
public enum ComplaintState { Sending, Accepted, Waiting, Refused }

/// Complaints not taken by the intake yet, one JSON line each: a complaint made without a network must survive the end of the program. The intake takes a record up to 7 days old; an older one is dropped here, with margin. Same as Android `ComplaintQueue`.
public sealed class ComplaintQueue(string path)
{
    public const int Capacity = 50; public const long MaxAgeMs = 6L * 24 * 3600 * 1000; readonly object _gate = new();
    public void Add(ComplaintRecord record) { if (!record.IsValid) return; lock (_gate) Write(Read().Append(record).TakeLast(Capacity).ToList()); }
    public IReadOnlyList<ComplaintRecord> Pending(long now) { lock (_gate) { var all = Read(); var fresh = all.Where(r => now - r.ObservedAtMs <= MaxAgeMs).ToList(); if (fresh.Count != all.Count) Write(fresh); return fresh; } }
    public void Remove(IEnumerable<string> ids) { var gone = ids.ToHashSet(); lock (_gate) Write(Read().Where(r => !gone.Contains(r.ReportId)).ToList()); }

    List<ComplaintRecord> Read() { try { return File.Exists(path) ? File.ReadAllLines(path).Select(ComplaintRecord.Restore).OfType<ComplaintRecord>().ToList() : new(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); } }
    void Write(List<ComplaintRecord> records)
    {
        if (records.Count == 0) { File.Delete(path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); var temp = path + ".tmp"; File.WriteAllLines(temp, records.Select(r => r.Stored())); File.Move(temp, path, true);
    }
}
