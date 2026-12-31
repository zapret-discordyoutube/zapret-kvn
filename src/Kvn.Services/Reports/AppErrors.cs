using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services.Reports;

/// Only with step `subscription`: whether it is our service's subscription and which way it was fetched.
/// `Direct`: how the way past the VPN ended. For a subscription of our own service only (schema 4, owner 2026-12-29: «мы сами должны видеть, что у людей не открывается подписка»): `Host` the name that did not answer, `Spare` helped | failed | none,
/// `SpareHost` the name that helped. The same as Android.
public sealed record SubscriptionFact(bool Ours, string Route, string Host = "", string Spare = "", string SpareHost = "", string Direct = "") { public bool Extended => Host.Length + Spare.Length + Direct.Length > 0; }
/// `Survived`: the exception was caught and the program goes on, so it is an error and not a critical one. It stays on this computer: only the severity of the error's group is made of it.
/// `Layer`: where a survived one happened, `window` or `background`. `Version`: the version that failed, when it is not the one that tells it (a crash is told by the next start, often after an update); empty = this one.
public sealed record AppError(string Step, string Code, IReadOnlyList<string>? Frames = null, SubscriptionFact? Subscription = null, bool Survived = false, string Layer = "", string Version = "") { public IReadOnlyList<string> FramesOrEmpty => Frames ?? Array.Empty<string>(); }
public sealed record AppErrorRecord(string ReportId, AppError Error, int Count, long OccurredAtMs, string AppVersion, string NetworkToken = "", AttemptDetails? Details = null) { public AttemptDetails DetailsOrEmpty => Details ?? new AttemptDetails(); }

/// App errors not about any server (port of `client_reports/app_errors.py`; vpnbot «app_error live» 2026-11-20, owner's decision). A code from a closed set of steps, how often it happened and, for a crash, only the frames - never a message, a path, an
/// address or a URL (a Windows stack trace holds `C:\Users\<name>`; frames keep only `Namespace.Type.Method:line`). vpnbot groups crashes itself (code + frames without lines); the app sends no hash.
public static class AppErrors
{
    public const string Kind = "app_error", StepStart = "start", StepSubscription = "subscription", StepUpdate = "update", StepPermission = "permission", StepCrash = "crash", StepStorage = "storage";
    public const int Schema = 1, MaxCount = 100_000, MaxFrames = 16, MaxPending = 32;
    /// One send per code and app version a day: a broken install does not flood (the rest is counted).
    public const long SendEveryMs = 24L * 3600 * 1000; const long FreshnessMarginMs = 3600L * 1000;
    public static readonly HashSet<string> Steps = new() { StepStart, StepSubscription, StepUpdate, StepPermission, StepCrash, StepStorage }, Routes = new() { "direct", "proxy", "tunnel" };
    static readonly Regex CodeRe = new(@"^[a-z]{1,16}:[A-Za-z0-9_.-]{1,64}\z", RegexOptions.Compiled), FrameRe = new(@"^[A-Za-z0-9_$.<>-]{1,72}:[0-9]{1,6}\z", RegexOptions.Compiled), ReportIdRe = new(@"^[0-9a-f]{32}\z", RegexOptions.Compiled),
        CodeValueBad = new(@"[^A-Za-z0-9_.-]", RegexOptions.Compiled), FrameNameBad = new(@"[^A-Za-z0-9_$.<>-]", RegexOptions.Compiled);
    static readonly string[] Packages = { "Kvn" };

    static string CutRunes(string s, int n, bool fromEnd = false) { var runes = s.EnumerateRunes().ToList(); if (runes.Count <= n) return s; var part = fromEnd ? runes.Skip(runes.Count - n) : runes.Take(n); var sb = new StringBuilder(); foreach (var r in part) sb.Append(r.ToString()); return sb.ToString(); }
    static string SubRunes(Regex bad, string s) { var sb = new StringBuilder(); foreach (var r in s.EnumerateRunes()) { var t = r.ToString(); sb.Append(bad.IsMatch(t) ? "_" : t); } return sb.ToString(); }

    /// `prefix:value` in the contract's shape; the value's other characters become `_`.
    public static string? Code(string prefix, string? value)
    {
        var cleaned = CutRunes(SubRunes(CodeValueBad, (value ?? "").Trim()), 64); var text = $"{prefix}:{cleaned}"; return CodeRe.IsMatch(text) ? text : null;
    }

    /// `name:line`: only allowed characters (the tail when too long), an unknown line is 0.
    public static string? Frame(string? name, int? line)
    {
        var cleaned = CutRunes(SubRunes(FrameNameBad, name ?? ""), 72, fromEnd: true).TrimStart('.'); if (cleaned.Length == 0) return null;
        var text = $"{cleaned}:{Math.Max(0, Math.Min(line ?? 0, 999_999))}"; return FrameRe.IsMatch(text) ? text : null;
    }

    /// A source file as a module name relative to the app's package, never a drive, a user dir or a path: `...\xray_fluent\application\controller.py` -> `xray_fluent.application.controller`; anything else -> its stem. (The Python apps' rule, kept for the
    /// golden; frames of this app come from `FramesOf`.)
    public static string ModuleOf(string? filename, IReadOnlyList<string>? packages = null)
    {
        var parts = Regex.Split(filename ?? "", @"[\\/]+").Where(p => p.Length > 0).ToList(); if (parts.Count == 0) return "unknown";
        var last = parts[^1]; var stem = last.EndsWith(".py") || last.EndsWith(".pyc") || last.EndsWith(".pyw") ? last[..last.LastIndexOf('.')] : last;
        for (int i = 0; i < parts.Count - 1; i++) if ((packages ?? new[] { "xray_fluent", "zapret_update" }).Contains(parts[i])) return string.Join('.', parts.Skip(i).Take(parts.Count - 1 - i).Append(stem));
        return stem;
    }

    /// An exception's frames, innermost first: `Namespace.Type.Method:line`. Only the app's own code (`Kvn.*`): the framework's frames say nothing about this app.
    public static List<string> FramesOf(Exception? error)
    {
        var found = new List<string>(); if (error is null) return found;
        foreach (var f in new StackTrace(error, true).GetFrames())
        {
            var method = f.GetMethod(); var type = method?.DeclaringType; if (type?.FullName is not { } full || !Packages.Any(p => full.StartsWith(p + ".", StringComparison.Ordinal))) continue;
            var item = Frame($"{full}.{method!.Name}", f.GetFileLineNumber()); if (item is not null) found.Add(item); if (found.Count == MaxFrames) break;
        }
        return found;
    }

    /// A task nobody awaited fails as an `AggregateException` with no stack of its own: such a report said nothing (8-10 of them per session on the owner's PC, 2026-12-01). The report names the exception inside it and takes its frames.
    public static Exception Innermost(Exception error) => error is AggregateException aggregate ? aggregate.Flatten().InnerExceptions.FirstOrDefault() is { } inner ? Innermost(inner) : error : error;
    public static AppError? CrashOf(Exception error) { error = Innermost(error); var code = Code("crash", error.GetType().Name); return code is null ? null : new AppError(StepCrash, code, FramesOf(error)); }

    /// A start that failed before any server was chosen: the core's own code (`runtime-errors.json`), `port:bind` for a local port conflict; the text itself is only classified here, never sent.
    public static AppError StartErrorOf(Exception? error)
    {
        if (error is null) return new AppError(StepStart, "start:failed");
        string found; try { found = Kvn.Cores.RuntimeErrors.Classify(error.Message).Code; } catch (Exception) { found = "CORE_UNCLASSIFIED"; }
        if (found == "LOCAL_BIND_COLLISION") return new AppError(StepStart, "port:bind");
        return new AppError(StepStart, Code("start", found) ?? "start:failed");
    }

    /// A subscription that could not be fetched: the HTTP class when the server answered, else the transport error.
    public static AppError? SubscriptionErrorOf(int? status, Exception? error, bool ours, string route)
    {
        var value = status is { } s ? (s is >= 400 and <= 499 ? "http_4xx" : s is >= 500 and <= 599 ? "http_5xx" : "http_other") : TransportOf(error); var found = Code("sub", value); if (found is null) return null;
        return new AppError(StepSubscription, found, null, new SubscriptionFact(ours, Routes.Contains(route) ? route : "direct"));
    }

    static readonly HashSet<string> Spares = new() { "helped", "failed", "none" }, Directs = new() { "dns", "timeout", "tls", "reset", "refused", "unreachable", "http_4xx", "http_5xx", "other", "skipped" };
    static readonly Regex HostRe = new(@"^(?:[a-z0-9-]{1,63}\.)+[a-z0-9-]{2,63}$", RegexOptions.Compiled);
    static bool NamesFit(SubscriptionFact f) => (f.Direct.Length == 0 || Directs.Contains(f.Direct)) && (f.Spare.Length == 0 || Spares.Contains(f.Spare)) && (f.Ours || f.Host.Length + f.SpareHost.Length == 0 /* the name of a foreign provider is nobody's business */)
        && new[] { f.Host, f.SpareHost }.All(h => h.Length == 0 || HostRe.IsMatch(h)) && (f.SpareHost.Length == 0 || f.Spare == "helped");
    public const int SchemaNames = 4;

    /// The same from what the library tells about a fetch.
    public static AppError? SubscriptionErrorOf(FetchTrouble t)
    {
        var found = Code("sub", t.Status is { } s ? (s is >= 400 and <= 499 ? "http_4xx" : s is >= 500 and <= 599 ? "http_5xx" : "http_other") : t.Kind); if (found is null) return null;
        return new AppError(StepSubscription, found, null, new SubscriptionFact(t.Ours, t.Route, t.Ours ? t.Host : "", t.Ours ? t.Spare : "", t.Ours ? t.SpareHost : "", t.Direct));
    }

    /// What a failed request was: the cause chain of the exception and its words. (The words are those of .NET and of Windows; the Python app asks the same questions of its own exceptions.)
    public static string TransportOf(Exception? error)
    {
        var chain = new List<Exception>(); for (var current = error; current is not null && chain.Count < 8; current = current.InnerException) chain.Add(current);
        var text = string.Join(' ', chain.Select(c => c.Message)).ToLowerInvariant();
        if (chain.Any(c => c is TimeoutException or TaskCanceledException) || text.Contains("timed out") || text.Contains("timeout")) return "timeout";
        if (chain.Any(c => c is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData }) || text.Contains("no such host") || text.Contains("name or service") || text.Contains("getaddrinfo")) return "dns";
        if (chain.Any(c => c is AuthenticationException) || text.Contains("certificate") || text.Contains("ssl") || text.Contains("tls")) return "tls";
        if (chain.Any(c => c is SocketException { SocketErrorCode: SocketError.ConnectionRefused }) || text.Contains("refused")) return "refused";
        if (chain.Any(c => c is SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted }) || text.Contains("reset") || text.Contains("forcibly closed")) return "reset";
        if (chain.Any(c => c is IOException or SocketException or HttpRequestException)) return "unreachable";
        return "other";
    }

    public static bool IsValid(AppError e) => Steps.Contains(e.Step) && CodeRe.IsMatch(e.Code) && e.FramesOrEmpty.Count <= MaxFrames && e.FramesOrEmpty.All(f => FrameRe.IsMatch(f)) && (e.Subscription is null || (e.Step == StepSubscription && Routes.Contains(e.Subscription.Route) && NamesFit(e.Subscription)));

    /// Only what app errors carry: network type, settings, versions (never an address or a port).
    public static AttemptDetails Common(AttemptDetails d) => ReportContract.Cleaned(new AttemptDetails(null, null, null, null, d.NetworkType, d.Settings, d.Versions));

    /// The record of the batch body: exactly the contract's fields, `occurred_at` in the ingest's time.
    public static JsonObject RecordJson(string installId, string appName, string platform, AppErrorRecord r, string sentVia, long clockOffsetMs = 0)
    {
        var item = new JsonObject
        {
            ["kind"] = Kind, ["schema"] = ReportChecks.SubscriptionNamesLive && r.Error.Subscription is { Extended: true } ? SchemaNames : Schema, ["install_id"] = installId, ["report_id"] = r.ReportId, ["app"] = new JsonObject { ["name"] = appName, ["version"] = r.AppVersion, ["platform"] = platform },
            ["step"] = r.Error.Step, ["code"] = r.Error.Code, ["count"] = Math.Max(1, Math.Min(r.Count, MaxCount)), ["occurred_at"] = ReportContract.IsoUtc(r.OccurredAtMs + clockOffsetMs), ["sent_via"] = sentVia,
        };
        if (r.NetworkToken.Length > 0) item["network_token"] = r.NetworkToken;
        if (r.Error.FramesOrEmpty.Count > 0) item["frames"] = new JsonArray(r.Error.FramesOrEmpty.Select(f => (JsonNode)f).ToArray());
        if (r.Error.Subscription is { } f)
        {
            var told = new JsonObject { ["ours"] = f.Ours, ["route"] = f.Route }; if (ReportChecks.SubscriptionNamesLive) foreach (var (name, value) in new[] { ("host", f.Host), ("spare", f.Spare), ("spare_host", f.SpareHost), ("direct", f.Direct) }) if (value.Length > 0) told[name] = value;
            item["subscription"] = told;
        }
        foreach (var kv in ReportContract.DetailsJson(Common(r.DetailsOrEmpty))) item[kv.Key] = kv.Value?.DeepClone();
        return item;
    }

    static string Key(AppError e) => string.Join('|', e.Step, e.Code, string.Join(',', e.FramesOrEmpty), e.Subscription is null ? "" : $"{(e.Subscription.Ours ? "True" : "False")}/{e.Subscription.Route}" + (e.Subscription.Extended ? $"/{e.Subscription.Host}/{e.Subscription.Spare}/{e.Subscription.SpareHost}/{e.Subscription.Direct}" : ""));
    static string SendKey(AppErrorRecord r) => $"{r.Error.Code}|{r.AppVersion}";

    // ---- the process-wide sink: a crash in any thread, a failure deep in the importer or updater ----
    static Action<AppError>? _sink; static readonly List<AppError> Early = new(); static readonly object SinkLock = new();

    /// The reporter takes app errors from here on; those noted before it existed go now.
    public static void SetSink(Action<AppError>? sink)
    {
        List<AppError> early; lock (SinkLock) { _sink = sink; early = Early.ToList(); Early.Clear(); }
        if (sink is not null) foreach (var e in early) Call(sink, e);
    }

    /// An app error from anywhere in the app; never throws.
    public static void Note(AppError? error)
    {
        if (error is null) return; Action<AppError>? sink;
        lock (SinkLock) { sink = _sink; if (sink is null) { if (Early.Count < 8) Early.Add(error); return; } }
        Call(sink, error);
    }

    /// `survived`: the program goes on; `window`: the failure came from the window and not from the work behind it.
    public static void NoteCrash(Exception error, bool survived = false, bool window = false) { try { Note(CrashOf(error) is { } e ? e with { Survived = survived, Layer = !survived ? "" : window ? "window" : "background" } : null); } catch (Exception) { } }

    /// How an exception is written into the error signatures: `crash:<name>` of the layer `app` only when the program has ended; one it lived through goes by its bare name with its layer, as on Android (until 1.0.39 both were `crash:*` and were counted as crashes).
    public static (string Source, string Type, string Sample) SignatureOf(AppError e)
    {
        var type = e.Survived && e.Code.StartsWith("crash:", StringComparison.Ordinal) ? e.Code["crash:".Length..] : e.Code; return (e.Survived ? e.Layer.Length > 0 ? e.Layer : "background" : "app", type, type + " " + string.Join(" < ", e.FramesOrEmpty.Take(ErrorSignatures.MaxWhere)));
    }
    static void Call(Action<AppError> sink, AppError e) { try { sink(e); } catch (Exception) { } }

    /// Pending app errors on disk (one small JSON file): the same error while unsent adds to its count; after a send the next one of the same code and version waits `SendEveryMs`; at most `MaxPending`, dropped after the ingest's 7 days.
    public sealed class Store(string path, Func<long> nowMs)
    {
        readonly object _lock = new();

        public AppErrorRecord? Add(AppError error, string appVersion, string networkToken, AttemptDetails details, long? atMs = null)
        {
            if (!IsValid(error)) return null; var at = atMs ?? nowMs();
            lock (_lock)
            {
                var (pending, sent, seen) = Read(); var key = Key(error); AppErrorRecord record; int index = pending.FindIndex(o => Key(o.Error) == key && o.AppVersion == appVersion);
                if (index >= 0) { var old = pending[index]; record = old with { Count = Math.Min(old.Count + 1, MaxCount), OccurredAtMs = Math.Min(old.OccurredAtMs, at) }; pending[index] = record; }
                else { record = new AppErrorRecord(ReportContract.NewReportId(), error, 1, at, appVersion, ReportContract.IsNetworkToken(networkToken) ? networkToken : "", Common(details)); pending.Add(record); }
                if (pending.Count > MaxPending) pending.RemoveRange(0, pending.Count - MaxPending);
                Write(pending, sent, seen); return record;
            }
        }

        /// The errors that may go now, oldest first.
        public List<AppErrorRecord> Due(int limit)
        {
            var now = nowMs();
            lock (_lock)
            {
                var (pending, sent, seen) = Read(); var fresh = pending.Where(i => now - i.OccurredAtMs < ReportContract.MaxAgeMs - FreshnessMarginMs).ToList(); if (fresh.Count != pending.Count) Write(fresh, sent, seen);
                return fresh.Where(i => now - sent.GetValueOrDefault(SendKey(i), 0) >= SendEveryMs).Take(limit).ToList();
            }
        }

        /// The ingest took (or refused alone) these: they leave and their code waits a day. Repeats counted while one was on its way stay as a new pending error with a new report_id.
        public void Sent(IReadOnlyList<AppErrorRecord> records)
        {
            if (records.Count == 0) return; var now = nowMs();
            lock (_lock)
            {
                var (pending, sent, seen) = Read();
                foreach (var done in records)
                {
                    int i = pending.FindIndex(c => c.ReportId == done.ReportId);
                    if (i >= 0) { var current = pending[i]; if (current.Count > done.Count) pending[i] = current with { ReportId = ReportContract.NewReportId(), Count = current.Count - done.Count, OccurredAtMs = now }; else pending.RemoveAt(i); }
                    sent[SendKey(done)] = now;
                }
                sent = sent.Where(kv => now - kv.Value <= 2 * SendEveryMs).ToDictionary(kv => kv.Key, kv => kv.Value); Write(pending, sent, seen);
            }
        }

        public int Size() { lock (_lock) return Read().Item1.Count; }

        (List<AppErrorRecord>, Dictionary<string, long>, long) Read()
        {
            JsonNode? data; try { data = JsonNode.Parse(File.ReadAllText(path)); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return (new(), new(), 0); }
            if (data is not JsonObject o) return (new(), new(), 0);
            var pending = (o["pending"] as JsonArray ?? new JsonArray()).Select(Parse).Where(r => r is not null).Select(r => r!).ToList(); var sent = new Dictionary<string, long>();
            if (o["sent"] is JsonObject so) foreach (var kv in so) if (kv.Value is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<long>(out var at)) sent[kv.Key] = at;
            return (pending, sent, o["seen"] is JsonValue sv && sv.TryGetValue<long>(out var seen) ? seen : 0);
        }

        void Write(List<AppErrorRecord> pending, Dictionary<string, long> sent, long seen)
        {
            var data = new JsonObject { ["v"] = 1, ["pending"] = new JsonArray(pending.Select(Encode).ToArray()), ["sent"] = new JsonObject(sent.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))), ["seen"] = seen };
            try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); var tmp = path + ".tmp"; File.WriteAllText(tmp, PyJson.Dumps(data, false), new UTF8Encoding(false)); File.Move(tmp, path, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static JsonNode Encode(AppErrorRecord r)
    {
        var o = new JsonObject { ["id"] = r.ReportId, ["step"] = r.Error.Step, ["code"] = r.Error.Code, ["frames"] = new JsonArray(r.Error.FramesOrEmpty.Select(f => (JsonNode)f).ToArray()), ["count"] = r.Count, ["t"] = r.OccurredAtMs, ["ver"] = r.AppVersion, ["n"] = r.NetworkToken, ["x"] = ReportContract.DetailsJson(Common(r.DetailsOrEmpty)) };
        if (r.Error.Subscription is not null) { o["ours"] = r.Error.Subscription.Ours; o["route"] = r.Error.Subscription.Route; if (r.Error.Subscription is { Extended: true } f) { o["host"] = f.Host; o["spare"] = f.Spare; o["spare_host"] = f.SpareHost; o["direct"] = f.Direct; } }
        return o;
    }

    static AppErrorRecord? Parse(JsonNode? node)
    {
        if (node is not JsonObject raw) return null;
        try
        {
            string S(string k) { var p = raw[k]; return p is null ? "" : p is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.TryGetValue<bool>(out var b) ? (b ? "True" : "False") : v.ToString()) : throw new FormatException(); }
            SubscriptionFact? sub = raw["ours"] is JsonValue ov && ov.TryGetValue<bool>(out var ours) ? new SubscriptionFact(ours, S("route"), S("host"), S("spare"), S("spare_host"), S("direct")) : null;
            var frames = (raw["frames"] as JsonArray ?? new JsonArray()).Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : x?.ToString() ?? "None").ToList();
            var error = new AppError(S("step"), S("code"), frames, sub); var id = S("id"); var version = S("ver");
            if (!IsValid(error) || !ReportIdRe.IsMatch(id) || version.Length == 0) return null;
            var token = S("n"); long Num(string k) => raw.ContainsKey(k) ? ReportContract.PyInt(raw[k]) : throw new KeyNotFoundException(k);
            return new AppErrorRecord(id, error, (int)Math.Max(1, Math.Min(Num("count"), MaxCount)), Num("t"), version, ReportContract.IsNetworkToken(token) ? token : "", Common(ReportContract.DetailsFromQueue(raw["x"] as JsonObject ?? new JsonObject())));
        }
        catch (Exception e) when (e is FormatException or KeyNotFoundException or InvalidOperationException) { return null; }
    }
}
