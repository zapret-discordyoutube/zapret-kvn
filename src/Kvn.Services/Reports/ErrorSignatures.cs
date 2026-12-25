using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services.Reports;

/// One group of the same error in a window: what the server counts per install (app_error schema 2, docs/design/errors-and-auto-logs-v2.md; owner 2026-12-21 «такие же логи, как в Zapret GUI … быстрее находить ошибки»).
public sealed record ErrorGroup(string Sig, string ErrorKind, string Source, string Level, string Type, IReadOnlyList<string> Where, string Text, int Count, long FirstMs, long LastMs, string Sample, string Category = "", string Severity = "");

/// Error signatures: a journal line of level WARN or ERROR, an exception, a core exit, a frozen window or a busy thread becomes ONE group per signature per 15 minutes on the client, so the server can say «how many installs hit this».
/// The signature is the normalized text (numbers, addresses, names, ids replaced) with the kind, the source, the type and the top frames; the sample keeps one real line (secrets are masked before it gets here).
public static class ErrorSignatures
{
    public const int Schema = 2, MaxGroups = 200, MaxSampleBytes = 1024, MaxTextChars = 300, MaxWhere = 3;
    public static readonly string[] Kinds = { "exception", "log", "core", "stall", "cpu" };
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    /// Sending on: the intake takes schema 2 and compressed batches since 2026-12-22 09:56 MSK (c_m0ioo1n8ee, e1debf1227); the proof is ErrorSignaturesTests.Live_…. KVN_APP_ERROR_V2=0 turns it off (groups are kept, nothing goes).
    public static bool Live { get; set; } = Environment.GetEnvironmentVariable("KVN_APP_ERROR_V2") != "0";

    /// The type and the severity of the error (`Problems.ProblemCatalog`) travel as schema 3; the intake takes it since 26.12.2026 01:53 MSK (c_m0ioo1n8ee). A record without them (kept by an older version) goes as schema 2: the two fields in schema 2 are refused. KVN_APP_ERROR_V3=0 turns it off.
    public static bool CarriesProblem { get; set; } = Environment.GetEnvironmentVariable("KVN_APP_ERROR_V3") != "0";

    static readonly Regex Url = new(@"(?i)[a-z][a-z0-9+.-]*://\S+", RegexOptions.Compiled);
    static readonly Regex Ipv6 = new(@"(?i)(?<![0-9a-f:.])(?=[0-9a-f:]*(?:::|[a-f]|(?:[0-9a-f]*:){3}))(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?![0-9a-f:.])", RegexOptions.Compiled);
    static readonly Regex Ipv4 = new(@"(?<!\d)\d{1,3}[._-]\d{1,3}[._-]\d{1,3}[._-]\d{1,3}(?::\d{1,5})?(?!\d)", RegexOptions.Compiled);
    static readonly Regex Guid = new(@"(?i)\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", RegexOptions.Compiled);
    static readonly Regex Hex = new(@"(?i)\b(?=[0-9a-f]*[a-f])(?=[0-9a-f]*\d)[0-9a-f]{8,}\b", RegexOptions.Compiled);
    static readonly Regex Host = new(@"(?i)\b(?:[a-z0-9-]{1,63}\.)+(?:[a-z]{2,24})\b(?::\d{1,5})?", RegexOptions.Compiled);
    static readonly Regex Quoted = new(@"«[^»]{0,200}»", RegexOptions.Compiled);
    static readonly Regex WinPath = new(@"(?i)\b[a-z]:\\[^\s:*?""<>|]+", RegexOptions.Compiled);
    static readonly Regex Number = new(@"\d+(?:[.,]\d+)?", RegexOptions.Compiled);
    static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    static bool OwnName(string s) => s.StartsWith("Kvn.", StringComparison.Ordinal) || s.StartsWith("System.", StringComparison.Ordinal) || s.StartsWith("Microsoft.", StringComparison.Ordinal) || s.StartsWith("io.github.", StringComparison.Ordinal);

    static readonly Regex StallBusy = new(@"занят: (.*?); за это время", RegexOptions.Compiled), StallPlace = new(@"окно было в \(снимков \d+\): (.*?) \d+%", RegexOptions.Compiled), Offset = new(@"(?i)\b0x[0-9a-f]+\b", RegexOptions.Compiled);

    /// Lines of the core that report no problem: Xray says at every start which of its transports it does not recommend, and that it has started, as warnings (five signatures on 180 of 380 installs of 1.0.12). Android: `problemOf`.
    public static bool Reminder(string source, string text) => source == "xray" && (text.StartsWith("common/errors: The feature ", StringComparison.Ordinal) && text.Contains("deprecated", StringComparison.Ordinal) || text.StartsWith("core: Xray ", StringComparison.Ordinal) && text.EndsWith(" started", StringComparison.Ordinal));

    /// What kind a journal line is and the text its signature is made of. A frozen window (source «ui», «интерфейс не отвечал …») is a «stall» named by what was busy and the first stack the watchdog saw;
    /// the rest of that line (timings, other stacks, the sample frame with its offsets) changes every time. The owner's real day: 12 stall lines became 7 groups (5 of them one freeze inside UI Automation).
    public static (string Kind, string Text) Classify(string source, string text)
    {
        if (source == "ui" && text.StartsWith("интерфейс не отвечал", StringComparison.Ordinal))
        {
            var busy = StallBusy.Match(text); var place = StallPlace.Match(text);
            return ("stall", $"интерфейс не отвечал; занят: {(busy.Success ? busy.Groups[1].Value : "")}; окно было в: {(place.Success ? place.Groups[1].Value : "")}");
        }
        return ("log", text);
    }

    /// The text with everything that changes between two occurrences of the same error replaced: what is left names the error, not the case.
    public static string Normalize(string? text)
    {
        var t = text ?? "";
        t = Url.Replace(t, "<url>"); t = WinPath.Replace(t, "<path>"); t = Offset.Replace(t, "<hex>"); t = Guid.Replace(t, "<id>"); t = Ipv6.Replace(t, "<ip>"); t = Ipv4.Replace(t, "<ip>"); t = Hex.Replace(t, "<hex>");
        t = Host.Replace(t, m => OwnName(m.Value) ? m.Value : "<host>");
        t = Quoted.Replace(t, "«…»"); t = Number.Replace(t, "#"); t = Spaces.Replace(t, " ").Trim();
        return t.Length <= MaxTextChars ? t : t[..MaxTextChars];
    }

    /// First 16 hex of SHA-256 over the parts that name the error.
    public static string Sig(string errorKind, string source, string type, string normalizedText, IReadOnlyList<string>? where)
    {
        var frames = (where ?? Array.Empty<string>()).Take(MaxWhere).Select(f => Regex.Replace(f, @":\d+$", ""));   // a frame without its line: a rebuild moves lines, the error stays the same
        var key = string.Join('|', errorKind, source, type, normalizedText, string.Join(',', frames));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
    }

    /// At most MaxSampleBytes of UTF-8, cut on a character.
    public static string Cut(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) <= MaxSampleBytes) return text;
        var sb = new StringBuilder(); int bytes = 0; foreach (var r in text.EnumerateRunes()) { int n = r.Utf8SequenceLength; if (bytes + n > MaxSampleBytes - 3) break; sb.Append(r.ToString()); bytes += n; }
        return sb.Append('…').ToString();
    }

    /// The record of the /v1/reports batch (contract agreed with the intake 2026-12-21 18:53: the record kind stays app_error, the error's own kind is error_kind).
    public static JsonObject RecordJson(string installId, string appName, string platform, string version, ErrorGroup g, string sentVia, string networkToken = "", long clockOffsetMs = 0, string? reportId = null)
    {
        var o = new JsonObject
        {
            ["kind"] = AppErrors.Kind, ["schema"] = Schema, ["install_id"] = installId, ["report_id"] = reportId ?? ReportContract.NewReportId(), ["app"] = new JsonObject { ["name"] = appName, ["version"] = version, ["platform"] = platform },
            ["sig"] = g.Sig, ["count"] = Math.Max(1, Math.Min(g.Count, AppErrors.MaxCount)), ["occurred_at"] = ReportContract.IsoUtc(g.LastMs + clockOffsetMs), ["sent_via"] = sentVia,
        };
        if (ReportContract.IsNetworkToken(networkToken)) o["network_token"] = networkToken;
        if (g.Sig == "overflow") return o;
        if (CarriesProblem && g.Category.Length > 0 && g.Severity.Length > 0) { o["schema"] = 3; o["category"] = g.Category; o["severity"] = g.Severity; }
        o["error_kind"] = g.ErrorKind; o["source"] = CleanSource(g.Source); o["level"] = g.Level; if (CleanName(g.Type) is { Length: > 0 } type) o["type"] = type;
        o["where"] = new JsonArray(g.Where.Take(MaxWhere).Select(CleanName).Where(f => f.Length > 0).Select(f => (JsonNode)f).ToArray());
        o["text"] = Printable(g.Text); o["first"] = ReportContract.IsoUtc(g.FirstMs + clockOffsetMs); if (Cut(Printable(g.Sample)) is { Length: > 0 } sample) o["sample"] = sample;
        return o;
    }

    // What the intake takes (its rules of 2026-12-22): one sign outside them refuses the whole record.
    /// Signatures in one request at most: the intake takes 128 KB of JSON and a full record is about 2 KB. The real limit is the compressed body (IngestHosts.MaxBodyBytes).
    public const int PerBatch = 40;
    /// The gzip body of one /v1/reports request.
    public static byte[] Body(IReadOnlyList<ErrorGroupStore.Pending> batch, string installId, string appName, string platform, string sentVia, string networkToken, long clockOffsetMs)
    {
        var items = new JsonArray(batch.Select(p => (JsonNode)RecordJson(installId, appName, platform, p.Version, p.Group, sentVia, networkToken, clockOffsetMs, p.ReportId)).ToArray());
        using var ms = new MemoryStream(); using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true)) gz.Write(Encoding.UTF8.GetBytes(PyJson.Dumps(new JsonObject { ["reports"] = items }, false)));
        return ms.ToArray();
    }
    const string Cyrillic = "абвгдеёжзийклмнопрстуфхцчшщъыьэюя"; static readonly string[] Latin = "a b v g d e e zh z i y k l m n o p r s t u f kh ts ch sh sch _ y _ e yu ya".Replace("_", "").Split(' ');
    /// The journal names some sources in Russian («окно», «пинг», «запуск»): they go in Latin letters, otherwise every one of them would arrive as underscores.
    public static string CleanSource(string source) { var s = Regex.Replace(string.Concat(source.Select(c => Cyrillic.IndexOf(char.ToLowerInvariant(c)) is >= 0 and var i ? Latin[i] : c.ToString())), "[^A-Za-z0-9_.:/ -]", "_").Trim(); s = s.Length <= 64 ? s : s[..64]; return s.Length == 0 ? "app" : s; }
    /// An exception's type or a frame: no spaces and no slashes, at most 200 signs.
    public static string CleanName(string name) { var s = Regex.Replace(Printable(name), @"[\s/\\]+", ""); return s.Length <= 200 ? s : s[..200]; }
    /// Control signs other than a new line and a tab are refused by the intake.
    public static string Printable(string text) => text.Any(c => char.IsControl(c) && c is not ('\n' or '\t')) ? new string(text.Where(c => !char.IsControl(c) || c is '\n' or '\t').ToArray()) : text;
}

/// The client's rollup: every error noted from any thread is added to its group; Take hands over the groups so far (at most MaxGroups, the rest as one «overflow» group) and starts a new window.
public sealed class ErrorCollector(Func<long> nowMs)
{
    readonly object _gate = new(); readonly Dictionary<string, ErrorGroup> _open = new(); int _overflow;

    public void Note(string errorKind, string source, string level, string type, IReadOnlyList<string>? where, string text, string sample, string category = "", string severity = "")
    {
        if (Array.IndexOf(ErrorSignatures.Kinds, errorKind) < 0) return;
        var norm = ErrorSignatures.Normalize(text); var frames = (where ?? Array.Empty<string>()).Take(ErrorSignatures.MaxWhere).ToList(); var sig = ErrorSignatures.Sig(errorKind, source, type, norm, frames); var now = nowMs();
        lock (_gate)
        {
            if (_open.TryGetValue(sig, out var g)) { _open[sig] = g with { Count = g.Count + 1, LastMs = now, Severity = severity }; return; }
            if (_open.Count >= ErrorSignatures.MaxGroups) { _overflow++; return; }
            _open[sig] = new ErrorGroup(sig, errorKind, source, level, type, frames, norm, 1, now, now, ErrorSignatures.Cut(sample), category, severity);
        }
    }

    public bool Any { get { lock (_gate) return _open.Count > 0 || _overflow > 0; } }

    public List<ErrorGroup> Take()
    {
        lock (_gate)
        {
            var list = _open.Values.OrderBy(g => g.FirstMs).ToList(); var now = nowMs();
            if (_overflow > 0) list.Add(new ErrorGroup("overflow", "", "", "", "", Array.Empty<string>(), "", _overflow, now, now, ""));
            _open.Clear(); _overflow = 0; return list;
        }
    }
}

/// Groups waiting to be sent, on disk (a crash must not lose the window that led to it): at most MaxKept, none older than six days (the intake takes seven), each with its own report id and the app version it happened in.
public sealed class ErrorGroupStore(string path, Func<long> nowMs)
{
    public const int MaxKept = 400; const long MaxAgeMs = 6L * 24 * 3600 * 1000;
    public sealed record Pending(string ReportId, string Version, ErrorGroup Group);
    readonly object _lock = new();

    public void Add(IEnumerable<ErrorGroup> groups, string version)
    {
        lock (_lock) { var all = Read(); all.AddRange(groups.Select(g => new Pending(ReportContract.NewReportId(), version, g))); Write(Trim(all)); }
    }
    public List<Pending> Due(int limit) { lock (_lock) { var all = Read(); var kept = Trim(all); if (kept.Count != all.Count) Write(kept); return kept.Take(limit).ToList(); } }
    public void Sent(IEnumerable<Pending> done) { lock (_lock) { var ids = done.Select(d => d.ReportId).ToHashSet(); Write(Read().Where(p => !ids.Contains(p.ReportId)).ToList()); } }
    public int Size() { lock (_lock) return Read().Count; }

    List<Pending> Trim(List<Pending> all) { var now = nowMs(); var fresh = all.Where(p => now - p.Group.LastMs < MaxAgeMs).ToList(); return fresh.Count > MaxKept ? fresh.Skip(fresh.Count - MaxKept).ToList() : fresh; }

    List<Pending> Read()
    {
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject o || o["pending"] is not JsonArray a) return new();
            var list = new List<Pending>();
            foreach (var n in a.OfType<JsonObject>())
            {
                string S(string k) => n[k]?.GetValue<string>() ?? ""; long L(string k) => n[k]?.GetValue<long>() ?? 0;
                var g = new ErrorGroup(S("sig"), S("error_kind"), S("source"), S("level"), S("type"), (n["where"] as JsonArray ?? new JsonArray()).Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList(), S("text"), (int)L("count"), L("first"), L("last"), S("sample"), S("category"), S("severity"));
                if (g.Sig.Length > 0 && S("id").Length == 32) list.Add(new Pending(S("id"), S("ver"), g));
            }
            return list;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { return new(); }
    }

    void Write(List<Pending> all)
    {
        var data = new JsonObject { ["v"] = 1, ["pending"] = new JsonArray(all.Select(p => (JsonNode)new JsonObject
        {
            ["id"] = p.ReportId, ["ver"] = p.Version, ["sig"] = p.Group.Sig, ["error_kind"] = p.Group.ErrorKind, ["source"] = p.Group.Source, ["level"] = p.Group.Level, ["type"] = p.Group.Type,
            ["where"] = new JsonArray(p.Group.Where.Select(w => (JsonNode)w).ToArray()), ["text"] = p.Group.Text, ["count"] = p.Group.Count, ["first"] = p.Group.FirstMs, ["last"] = p.Group.LastMs, ["sample"] = p.Group.Sample, ["category"] = p.Group.Category, ["severity"] = p.Group.Severity,
        }).ToArray()) };
        try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!); var tmp = path + ".tmp"; File.WriteAllText(tmp, data.ToJsonString()); File.Move(tmp, path, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
