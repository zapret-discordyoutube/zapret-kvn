using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services.Reports;

/// One button sends the app's diagnostics to the server, automatic triggers send a cleaned summary, and the install's short code is shown everywhere (owner 2026-12-07 17:41-17:42: «a button
/// that sends the log for analysis, no zips», «a unique identifier displayed everywhere when an error occurs, so a user's photo tells me where, what and for whom»). The contract is
/// docs/design/diagnostics-upload.md, agreed with the report intake (vpnbot): POST /v1/diagnostics, gzip JSON parts of at most 256 KB, 4 MB per upload, live tail for 10 minutes after the
/// button, automatic uploads with an empty log and no addresses at all, one per trigger per 24 h.
public sealed class DiagnosticsUpload
{
    public const int MaxPartGzipBytes = 256 * 1024, MaxUploadBytes = 4 * 1024 * 1024, MaxButtonPerDay = 5;
    /// The journal a press sends at once (m0ioo 2026-12-07 on the first real uploads: 3.7 MB a press left the live tail no room under the 4 MB cap, and the intake keeps 128 MB a day for everyone):
    /// about 1.25 MB of the newest lines; the live tail may use what is left of the 4 MB, never more.
    public const int ButtonTailBytes = 1_250_000;
    /// KVN_DIAG_LIVE_SECONDS shortens the live tail for the whole-cycle proof on win10 (tools/win10_diag_shots.ps1, so the closing part is seen); the app in the field never sets it.
    public static readonly TimeSpan LiveFor = double.TryParse(Environment.GetEnvironmentVariable("KVN_DIAG_LIVE_SECONDS"), out var liveSec) && liveSec > 0 ? TimeSpan.FromSeconds(liveSec) : TimeSpan.FromMinutes(10);
    public static readonly TimeSpan LiveEvery = TimeSpan.FromSeconds(30), ButtonEvery = TimeSpan.FromHours(24);
    public static readonly string[] Triggers = { "button", "live", "memory", "frozen", "failures", "crash", "engine", "cpu" };
    /// Contract v2 (docs/design/errors-and-auto-logs-v2.md, owner 2026-12-21 «более полные логи»): an automatic upload carries the compacted journal of this run, one per trigger per 6 h, at most 8 a day.
    /// The intake takes it since 2026-12-21 19:25 MSK (c_m0ioo1n8ee, 411720eb7d); the first live automatic upload with a journal got 202 at 19:28 (DiagnosticsUploadTests.Live_…). KVN_DIAG_AUTO_LOG=0 turns it off (the v1 rule: summary only, no addresses, 24 h).
    public static bool AutomaticCarriesLog { get; set; } = Environment.GetEnvironmentVariable("KVN_DIAG_AUTO_LOG") != "0";
    public static TimeSpan AutomaticEvery => AutomaticCarriesLog ? TimeSpan.FromHours(6) : TimeSpan.FromHours(24);
    public const int MaxAutomaticPerDay = 8, AutomaticJournalBytes = 7_000_000, CrashJournalBytes = 1_000_000;

    /// On since the intake answers 202 on /v1/diagnostics (2026-12-07 19:12 MSK, release 01b9da4069f1); `KVN_DIAG_UPLOAD=0` turns it off (the button hides, automatic triggers only write the journal).
    public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable("KVN_DIAG_UPLOAD") != "0";

    /// «KVN-3F9A-C21B-7E04»: the first 12 hex of the install id in groups of four (the admin lookup takes it with or without dashes).
    public static string ShortCode(string installId)
    {
        if (installId.Length < 12) return "KVN-????-????-????";
        var h = installId[..12].ToUpperInvariant(); return $"KVN-{h[..4]}-{h[4..8]}-{h[8..12]}";
    }

    // the same three patterns the intake refuses in an automatic part (400 automatic_carries_raw): the client replaces them first, so a bug cannot leak them
    static readonly Regex Ipv4 = new(@"(?<![\d.])(25[0-5]|2[0-4]\d|1?\d?\d)(\.(25[0-5]|2[0-4]\d|1?\d?\d)){3}(?![\d.])", RegexOptions.Compiled);
    // IPv6 v2 (2026-12-07, with m0ioo): compressed forms («2001:db8::1», «fe80::1») count, clock times («14:13:09», «17:38:52.514») do not: a candidate needs «::», a hex letter or three colons
    static readonly Regex Ipv6 = new(@"(?i)(?<![0-9a-f:.])(?=[0-9a-f:]*(?:::|[a-f]|(?:[0-9a-f]*:){3}))(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?![0-9a-f:.])", RegexOptions.Compiled);
    // the intake's own rule (vpnbot infra/secret_redaction.py, 2026-12-07) is stricter: four numbers joined by «.», «-» or «_» (node names such as nl-147-45-50-181, any «0.9.30.0») count as an address too
    static readonly Regex Ipv4Like = new(@"(?<!\d)\d{1,3}[._-]\d{1,3}[._-]\d{1,3}[._-]\d{1,3}(?!\d)", RegexOptions.Compiled);
    static readonly Regex Url = new(@"(?i)[a-z][a-z0-9+.-]*://\S*", RegexOptions.Compiled);
    public static string Clean(string text) => Ipv6.Replace(Ipv4Like.Replace(Ipv4.Replace(Url.Replace(text, "<url>"), "<ip>"), "<ip>"), "<ip6>");
    /// True when a text still carries what an automatic part must not (the intake's own rule).
    public static bool CarriesRaw(string text) => Ipv4.IsMatch(text) || Ipv4Like.IsMatch(text) || Url.IsMatch(text) || Ipv6.IsMatch(text);
    /// Every string of a summary cleaned (automatic uploads).
    public static JsonNode? CleanNode(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Select(kv => KeyValuePair.Create(kv.Key, CleanNode(kv.Value)))),
        JsonArray a => new JsonArray(a.Select(CleanNode).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var s) => JsonValue.Create(Clean(s)),
        null => null,
        _ => node.DeepClone(),
    };

    readonly Func<byte[], CancellationToken, Task<(int? Status, string Reply, int? RetryAfter)>> _send; readonly Func<string> _installId; readonly JsonObject _app; readonly string _stateFile; readonly Action<string> _log; readonly Func<DateTimeOffset> _now;
    readonly object _gate = new();

    public DiagnosticsUpload(Func<byte[], CancellationToken, Task<(int? Status, string Reply, int? RetryAfter)>> send, Func<string> installId, string platform, string version, string channel, string stateFile, Action<string> log, Func<DateTimeOffset>? now = null)
    { _send = send; _installId = installId; _app = new JsonObject { ["platform"] = platform, ["version"] = version, ["channel"] = channel }; _stateFile = stateFile; _log = log; _now = now ?? (() => DateTimeOffset.UtcNow); }

    public string Code => ShortCode(_installId());

    /// One part object as the contract writes it, before gzip.
    public JsonObject Part(string uploadId, int part, int parts, bool final, string trigger, JsonObject? summary, string log) => new()
    {
        ["schema"] = 1, ["install_id"] = _installId(), ["upload_id"] = uploadId, ["part"] = part, ["parts"] = parts, ["final"] = final, ["trigger"] = trigger, ["app"] = _app.DeepClone(),
        ["created"] = _now().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture), ["summary"] = summary, ["log"] = log,   // `created`: RFC 3339 in any culture (th-TH would write 2569, fa-IR 1405); the intake refuses anything else
    };

    public static byte[] Gzip(JsonObject part)
    {
        var raw = Encoding.UTF8.GetBytes(part.ToJsonString()); using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.SmallestSize, leaveOpen: true)) gz.Write(raw);
        return ms.ToArray();
    }

    /// The log lines cut into chunks whose parts stay under 256 KB gzip each and 4 MB in total: the NEWEST lines are kept when the whole tail does not fit (the moment of the problem is at the end).
    public static List<string> Chunks(IReadOnlyList<string> lines, int budgetBytes = MaxUploadBytes - 256 * 1024)
    {
        var kept = new List<string>(); long total = 0;
        for (int i = lines.Count - 1; i >= 0; i--) { long n = Encoding.UTF8.GetByteCount(lines[i]) + 1; if (total + n > budgetBytes) break; total += n; kept.Add(lines[i]); }
        kept.Reverse();
        // text compresses about 8-10 times: 1 MB of text per part keeps each part well under 256 KB gzip; a part that still comes out bigger is split again before it is sent
        var chunks = new List<string>(); var sb = new StringBuilder();
        foreach (var l in kept) { if (sb.Length > 0 && sb.Length + l.Length + 1 > 1_000_000) { chunks.Add(sb.ToString()); sb.Clear(); } sb.Append(l).Append('\n'); }
        if (sb.Length > 0 || chunks.Count == 0) chunks.Add(sb.ToString());
        return chunks;
    }

    public sealed record Result(bool Sent, string Code, string Message, string UploadId, int Parts);

    /// The button: the summary and the journal tail as parts 1..M, then the live tail for ten minutes (new lines every 30 s, same upload). Null `liveLines` sends no live tail.
    public async Task<Result> SendButtonAsync(JsonObject summary, IReadOnlyList<string> logTail, Func<IReadOnlyList<string>>? liveLines = null, CancellationToken ct = default)
    {
        if (!Enabled) return new(false, Code, "Отправка диагностики ещё не включена на сервере", "", 0);
        if (!Allow("button", MaxButtonPerDay, ButtonEvery)) return new(false, Code, "Сегодня диагностика уже отправлялась пять раз: следующая отправка завтра", "", 0);
        var uploadId = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var chunks = Chunks(logTail, ButtonTailBytes); int parts = chunks.Count; string code = Code; long used = chunks.Sum(c => (long)Encoding.UTF8.GetByteCount(c));
        for (int i = 0; i < parts; i++)
        {
            bool last = i == parts - 1 && liveLines is null;
            var r = await SendPartAsync(Part(uploadId, i + 1, liveLines is null ? parts : 0, last, "button", i == 0 ? summary : null, chunks[i]), ct);
            if (r.Error is { } err) return new(false, code, err, uploadId, i);
            if (r.Code.Length > 0) code = r.Code;
        }
        Note("button");
        if (liveLines is not null) _ = Task.Run(() => LiveAsync(uploadId, parts, used, liveLines, ct), CancellationToken.None);
        return new(true, code, $"Диагностика отправлена · {code}", uploadId, parts);
    }

    async Task LiveAsync(string uploadId, int sentParts, long usedBytes, Func<IReadOnlyList<string>> liveLines, CancellationToken ct)
    {
        var until = _now() + LiveFor; int part = sentParts; long room = MaxUploadBytes - 64 * 1024 - usedBytes;   // the intake counts the whole upload, tail included
        bool full = false;
        try
        {
            while (true)
            {
                var left = until - _now(); bool final = left <= LiveEvery;
                await Task.Delay(final ? (left > TimeSpan.Zero ? left : TimeSpan.Zero) : LiveEvery, ct);
                var lines = liveLines();
                if (lines.Count == 0 && !final) continue;
                var text = Chunks(lines, (int)Math.Clamp(room, 0, 1_000_000))[0]; long size = Encoding.UTF8.GetByteCount(text); room -= size;
                long wanted = lines.Sum(l => (long)Encoding.UTF8.GetByteCount(l) + 1);
                if (size < wanted || room <= 16 * 1024) { final = true; full = true; }   // the 4 MB of the upload are (almost) used: this part closes it
                var r = await SendPartAsync(Part(uploadId, ++part, 0, final, "live", null, text), ct);
                if (r.Error is not null) { _log($"[diagnostics] live tail stopped: {r.Error}"); return; }
                if (final) { _log($"[diagnostics] live tail finished, {part} parts{(full ? " (the upload is full)" : "")}"); return; }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// An automatic trigger. v2 (AutomaticCarriesLog): the summary and the compacted journal of this run as parts, oldest lines dropped over the budget; v1: only the cleaned summary, no log. Returns the reason when nothing was sent.
    public async Task<Result> SendAutomaticAsync(string trigger, JsonObject summary, IReadOnlyList<string>? journal = null, int journalBytes = AutomaticJournalBytes, CancellationToken ct = default)
    {
        if (!Enabled) return new(false, Code, "off", "", 0);
        if (!Allow(trigger, 1, AutomaticEvery)) return new(false, Code, "already sent for this trigger", "", 0);
        if (!AllowAutomaticToday()) return new(false, Code, "eight automatic uploads today already", "", 0);
        if (AutomaticCarriesLog && journal is not null)
        {
            var id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(); var chunks = Chunks(journal, journalBytes); string code = Code;
            for (int i = 0; i < chunks.Count; i++)
            {
                var rr = await SendPartAsync(Part(id, i + 1, chunks.Count, i == chunks.Count - 1, trigger, i == 0 ? summary : null, chunks[i]), ct);
                if (rr.Error is { } e2) return new(false, Code, e2, id, i);
                if (rr.Code.Length > 0) code = rr.Code;
            }
            Note(trigger); return new(true, code, "sent", id, chunks.Count);
        }
        var cleaned = (JsonObject)CleanNode(summary)!;
        if (CarriesRaw(cleaned.ToJsonString())) return new(false, Code, "summary still carries an address", "", 0);   // never sent: the intake would refuse it anyway
        var uploadId = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var r = await SendPartAsync(Part(uploadId, 1, 1, true, trigger, cleaned, ""), ct);
        if (r.Error is { } err) return new(false, Code, err, uploadId, 0);
        Note(trigger); return new(true, r.Code.Length > 0 ? r.Code : Code, "sent", uploadId, 1);
    }

    sealed record PartResult(string Code, string? Error);

    async Task<PartResult> SendPartAsync(JsonObject part, CancellationToken ct)
    {
        var body = Gzip(part);
        if (body.Length > MaxPartGzipBytes)
        {   // a chunk that compressed worse than text usually does: halve its log and send the halves as consecutive parts would break the numbering, so it is cut to fit instead
            var log = part["log"]?.GetValue<string>() ?? ""; part["log"] = log[(log.Length / 2)..]; body = Gzip(part);
            if (body.Length > MaxPartGzipBytes) return new("", "часть диагностики слишком большая");
        }
        var (status, reply, retry) = await _send(body, ct);
        if (status is null) return new("", "сервер диагностики не ответил");
        if (status == 429) return new("", $"сервер просит подождать{(retry is > 0 ? $" {retry} с" : "")}");
        if (status is 400 or 413) return new("", $"сервер не принял диагностику (HTTP {status})");
        if (status is not (200 or 202)) return new("", $"HTTP {status}");
        string code = ""; try { if (JsonNode.Parse(reply) is JsonObject o && o["code"] is JsonValue v && v.TryGetValue<string>(out var c)) code = c; } catch (System.Text.Json.JsonException) { }
        return new(code, null);
    }

    // ---- the client-side limits: button 5 per day, automatic 1 per trigger per 24 h (the intake enforces them too) ----
    Dictionary<string, List<long>> ReadState()
    {
        try { if (File.Exists(_stateFile) && JsonNode.Parse(File.ReadAllText(_stateFile)) is JsonObject o) return o.ToDictionary(kv => kv.Key, kv => (kv.Value as JsonArray)?.Select(x => x?.GetValue<long>() ?? 0).ToList() ?? new List<long>()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
        return new();
    }
    bool AllowAutomaticToday()
    {
        lock (_gate) { long cutoff = _now().ToUnixTimeMilliseconds() - (long)TimeSpan.FromHours(24).TotalMilliseconds; var st = ReadState(); return st.Where(kv => kv.Key is not ("button" or "live")).Sum(kv => kv.Value.Count(t => t >= cutoff)) < MaxAutomaticPerDay; }
    }
    bool Allow(string trigger, int perDay, TimeSpan? window = null)
    {
        lock (_gate) { long cutoff = _now().ToUnixTimeMilliseconds() - (long)(window ?? ButtonEvery).TotalMilliseconds; var st = ReadState(); return (st.GetValueOrDefault(trigger) ?? new()).Count(t => t >= cutoff) < perDay; }
    }
    void Note(string trigger)
    {
        lock (_gate)
        {
            long now = _now().ToUnixTimeMilliseconds(), cutoff = now - (long)ButtonEvery.TotalMilliseconds; var st = ReadState();
            var list = (st.GetValueOrDefault(trigger) ?? new()).Where(t => t >= cutoff).ToList(); list.Add(now); st[trigger] = list;
            try { Directory.CreateDirectory(Path.GetDirectoryName(_stateFile)!); File.WriteAllText(_stateFile, new JsonObject(st.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)new JsonArray(kv.Value.Select(v => (JsonNode?)v).ToArray())))).ToJsonString()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
