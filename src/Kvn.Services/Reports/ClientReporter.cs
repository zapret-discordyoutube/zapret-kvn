using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Cores;
namespace Kvn.Services.Reports;

public enum SendStatus { Available, Sending, Sent, Queued, NotOurs }

/// The last failure for the notice: what the path check found and what happened to the report. `DiagnosisText` is vpnbot's verdict text for this report (Russian, shown as is), or `ClientReporter.WaitingText` until it arrives; null - nothing to show yet
/// (the check is running).
/// `Line`: the line's name; `Notice`: what the person is told (`FailureNotice`: the local causes at once, otherwise the neutral line until vpnbot's verdict replaces it).
public sealed record FailureReport(int Attempt, bool Checking, string? DiagnosisText, string? Detail, SendStatus Status, string Line = "", Notice? Notice = null);

/// How the reporter talks to the ingest: one short connection per request. `proxyPort`: null = straight, past our own TUN too (`OwnTraffic`); a port = through the app's local HTTP proxy; 0 = a TUN session without that proxy, the request goes into the TUN by itself.
public interface IReportTransport
{
    /// POST /v1/reports: the status (null when nothing answered), the answer of an accepted batch and the `Date` header of the reply.
    Task<(int? Status, byte[]? Body, string? Date)> PostAsync(string host, byte[] body, int? proxyPort, CancellationToken ct);
    Task<byte[]?> GetAsync(string url, int? proxyPort, int maxBytes, CancellationToken ct);
    /// POST /v1/reports with a gzip body (error signatures; the intake takes compressed batches since 2026-12-22). A transport that does not know it answers nothing.
    Task<(int? Status, byte[]? Body, string? Date)> PostGzipAsync(string host, byte[] gzipBody, int? proxyPort, CancellationToken ct) => Task.FromResult<(int?, byte[]?, string?)>((null, null, null));
    /// GET /v1/lines with `If-None-Match`: the status, the body of a 200 and the ETag. Also the question that finds the way for a send (`IntakeWays`). A transport that does not know the path says «not changed»: every name of it answers.
    Task<(int? Status, byte[]? Body, string? Etag)> GetLinesAsync(string host, string? etag, int? proxyPort, CancellationToken ct) => Task.FromResult<(int?, byte[]?, string?)>((304, null, null));
    /// POST /v1/diagnostics with a gzip body (docs/design/diagnostics-upload.md): the status, the reply and the Retry-After seconds of a 429. A transport that does not know the path answers nothing.
    Task<(int? Status, byte[]? Body, int? RetryAfter)> PostDiagnosticsAsync(string host, byte[] gzipBody, int? proxyPort, CancellationToken ct) => Task.FromResult<(int?, byte[]?, int?)>((null, null, null));
}

public sealed class HttpReportTransport : IReportTransport
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15); public const int MaxReplyBytes = 64 * 1024;
    /// Answers are asked packed: the marks are 32 KB plain and 3 KB packed, and part of the networks freeze a straight connection after about 16 KB.
    static HttpClient Make(int? proxyPort, bool follow = false)
    {
        bool tunnel = proxyPort is > 0; var handler = new SocketsHttpHandler { UseProxy = tunnel, Proxy = tunnel ? new System.Net.WebProxy($"http://127.0.0.1:{proxyPort}") : null, PooledConnectionLifetime = tunnel ? TimeSpan.FromMinutes(2) : TimeSpan.Zero, PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30), ConnectTimeout = Timeout, AllowAutoRedirect = follow, AutomaticDecompression = System.Net.DecompressionMethods.GZip };
        if (proxyPort is null) OwnTraffic.GoStraight(handler); return new(handler) { Timeout = Timeout };
    }

    /// Straight every request has its own connection: the filter counts packets per connection (`IngestHosts.MaxBodyBytes`). Through the VPN the client stays, so a report goes on the connection of the question that found the way: a new one costs seconds on a weak line.
    static readonly object Gate = new(); static (int Port, HttpClient Http)? _kept;
    sealed class Lease(HttpClient http, bool own) : IDisposable { public HttpClient Http => http; public void Dispose() { if (own) http.Dispose(); } }
    static Lease Client(int? proxyPort)
    {
        if (proxyPort is not > 0) return new(Make(proxyPort), true);
        lock (Gate) { if (_kept?.Port != proxyPort) _kept = (proxyPort.Value, Make(proxyPort)); return new(_kept!.Value.Http, false); }
    }

    public Task<(int? Status, byte[]? Body, string? Date)> PostAsync(string host, byte[] body, int? proxyPort, CancellationToken ct) => PostReportsAsync(host, body, false, proxyPort, ct);
    public Task<(int? Status, byte[]? Body, string? Date)> PostGzipAsync(string host, byte[] gzipBody, int? proxyPort, CancellationToken ct) => PostReportsAsync(host, gzipBody, true, proxyPort, ct);

    static async Task<(int? Status, byte[]? Body, string? Date)> PostReportsAsync(string host, byte[] body, bool gzip, int? proxyPort, CancellationToken ct)
    {
        try
        {
            using var lease = Client(proxyPort); var client = lease.Http; using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/v1/reports") { Content = new ByteArrayContent(body) }; request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json"); if (gzip) request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip"); request.Headers.ConnectionClose = proxyPort is not > 0;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); var date = response.Headers.TryGetValues("Date", out var d) ? d.FirstOrDefault() : null; int status = (int)response.StatusCode; byte[]? reply = null;
            if (status is 200 or 202) { try { await using var s = await response.Content.ReadAsStreamAsync(ct); var all = new MemoryStream(); var buffer = new byte[8192]; int n; while (all.Length < MaxReplyBytes && (n = await s.ReadAsync(buffer, ct)) > 0) all.Write(buffer, 0, n); reply = all.ToArray(); } catch (IOException) { } }
            return (status, reply, date);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException) { return (null, null, null); }
    }

    public async Task<(int? Status, byte[]? Body, int? RetryAfter)> PostDiagnosticsAsync(string host, byte[] gzipBody, int? proxyPort, CancellationToken ct)
    {
        try
        {
            using var lease = Client(proxyPort); var client = lease.Http; using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/v1/diagnostics") { Content = new ByteArrayContent(gzipBody) };
            request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json"); request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip"); request.Headers.ConnectionClose = proxyPort is not > 0;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); int status = (int)response.StatusCode;
            int? retry = response.Headers.RetryAfter?.Delta is { } delta ? (int)delta.TotalSeconds : null;
            byte[]? reply = null; try { await using var s = await response.Content.ReadAsStreamAsync(ct); var all = new MemoryStream(); var buffer = new byte[8192]; int n; while (all.Length <= MaxReplyBytes && (n = await s.ReadAsync(buffer, ct)) > 0) all.Write(buffer, 0, n); reply = all.Length <= MaxReplyBytes ? all.ToArray() : null; } catch (Exception e) when (e is IOException or HttpRequestException) { }
            return (status, reply, retry);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException) { return (null, null, null); }
    }

    public async Task<(int? Status, byte[]? Body, string? Etag)> GetLinesAsync(string host, string? etag, int? proxyPort, CancellationToken ct)
    {
        try
        {
            using var lease = Client(proxyPort); var client = lease.Http; using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}{LineMarksBook.Path}"); request.Headers.ConnectionClose = proxyPort is not > 0; if (etag is not null) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); int status = (int)response.StatusCode; var tag = response.Headers.TryGetValues("ETag", out var t) ? t.FirstOrDefault() : null; if (status != 200) return (status, null, tag);
            await using var s = await response.Content.ReadAsStreamAsync(ct); var all = new MemoryStream(); var buffer = new byte[8192]; int n; while (all.Length <= LineMarksBook.MaxBytes && (n = await s.ReadAsync(buffer, ct)) > 0) all.Write(buffer, 0, n);
            return (status, all.Length <= LineMarksBook.MaxBytes ? all.ToArray() : null, tag);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException) { return (null, null, null); }
    }

    public async Task<byte[]?> GetAsync(string url, int? proxyPort, int maxBytes, CancellationToken ct)
    {
        try
        {
            // the entry page answers through a redirect to its own content host
            using var client = Make(proxyPort, follow: true); using var request = new HttpRequestMessage(HttpMethod.Get, url); request.Headers.ConnectionClose = proxyPort is not > 0; using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); if ((int)response.StatusCode != 200) return null;
            await using var s = await response.Content.ReadAsStreamAsync(ct); var all = new MemoryStream(); var buffer = new byte[8192]; int n; while (all.Length <= maxBytes && (n = await s.ReadAsync(buffer, ct)) > 0) all.Write(buffer, 0, n); return all.Length <= maxBytes ? all.ToArray() : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException) { return null; }
    }
}

/// Network side of the connection reports (port of `client_reports/reporter.py`): queue on disk, send directly first, then via the tunnel. The decisions (contract, classification, queue, token) live in `ReportContract`. Here: the install id,
/// `GET /v1/network` (only directly - through the tunnel the ingest would see the VPN server's network), `POST /v1/reports` and the one functional HTTPS probe through the Xray relay after a VLESS connect (owner decision 19.11.2026). No timers: work
/// runs when a report is queued and at start-up.
/// Schema 3 (vpnbot «schema 3 live» / «completion live» 2026-11-19): the app sends facts, vpnbot judges and answers with a verdict per report, whose text goes onto the failure notice. A failure goes at once; when the path is checked (rarely:
/// `PathCheckPerServerMs`, `PathCheckPerInstallMs`) the same report follows whole. The «Отправить отчёт» button is `ForceReport`. After a success the flow is measured through the session, once per server per `FlowCheckPerServerMs`.
/// `enabled` false (a Dev build, a test run): nothing is written to the queue and nothing leaves; the notice and the path check still work.
public sealed class ClientReporter
{
    public const string AppName = "zapret-kvn-next", Platform = "windows", WaitingText = "Разбор сбоя появится, когда отчёт дойдёт до сервиса.";
    public const int AppErrorsPerBatch = 20;
    public const long TokenRetryMs = 10L * 60 * 1000; long _tokenFailedAt = long.MinValue / 2;
    public const long PathCheckPerServerMs = 24L * 3600 * 1000, PathCheckPerInstallMs = 10L * 60 * 1000, FlowCheckPerServerMs = 6L * 3600 * 1000;

    readonly string _root; readonly AppIdentity _app; readonly bool _enabled; readonly ReportQueue _queue; readonly ReportContract.NetworkTokenCache _tokens; readonly IngestHostCache _ingest; readonly Random _random;
    readonly Func<int?> _tunnelProxyPort; readonly Func<bool> _directIsDirect; readonly Action<string> _log; readonly Func<long> _now; readonly IReportTransport _transport; readonly BlockProbe? _probe; readonly Func<int?, Task<Check?>> _flowProbe; readonly NoDataProbe? _noDataProbe;
    readonly Func<Relay, Task<string>> _relayCheck; readonly Func<AttemptDetails> _context; readonly Func<string, string?> _serverAddress; readonly AppErrors.Store _appErrors;
    readonly ReportContract.ReportClock _clock = new(); readonly Dictionary<string, long> _sentOffsets = new(), _failedHosts = new(), _probedAt = new(), _flowCheckedAt = new(); readonly Dictionary<string, ServerVerdict> _verdicts = new();
    readonly object _lock = new(), _failureLock = new(); readonly FlushGate _flushGate = new(); volatile bool _stoppedUntilNext; Pending? _failure;
    readonly Func<long, IReadOnlyList<string>> _coreLinesSince; (string Id, string Line, long At)? _lastFailure;
    /// An attempt on another line this soon after a failure names it (`prev_report_id`): the failover's or the person's next line is the control line of the failed one (agreed with vpnbot 2026-12-03 instead of a control probe).
    public const long PrevLinkMs = 120_000;
    public event Action<FailureReport?>? FailureChanged;
    /// The path check of a failed line got an answer from somewhere else past the VPN: the internet of this PC works, the line does not.
    public event Action? InternetProven;
    public bool Enabled => _enabled;

    sealed class Pending(int attempt, ServerRef? reference, string scheme, ReportContract.AttemptFacts facts, long elapsedMs, long attemptedAtMs, ProbeTarget? target, string name)
    {
        public readonly int Attempt = attempt; public readonly ServerRef? Ref = reference; public readonly string Scheme = scheme, Name = name; public ReportContract.AttemptFacts Facts = facts; public readonly long ElapsedMs = elapsedMs, AttemptedAtMs = attemptedAtMs; public readonly ProbeTarget? Target = target;
        public bool Checking, Checked, Running; public Relay? Relay; public Dictionary<string, Check> Checks = new(); public string? ProbedAddress; public object? Warp; public AttemptRecord? Record;
        public string ReportId = ReportContract.NewReportId(), KeyFp = "", StartError = "", PrevReportId = "";
        public SendStatus Status = reference is null && target is null ? SendStatus.NotOurs : SendStatus.Available;
    }

    public ClientReporter(string root, string appVersion, Func<int?> tunnelProxyPort, Func<bool>? directIsDirect = null, Action<string>? log = null, Func<long>? nowMs = null, IReportTransport? transport = null, BlockProbe? probe = null, Func<int?, Task<Check?>>? flowProbe = null,
        NoDataProbe? noDataProbe = null, Func<Relay, Task<string>>? relayCheck = null, Func<AttemptDetails>? context = null, Func<string, string?>? serverAddress = null, bool enabled = false, Random? random = null,
        Func<long, IReadOnlyList<string>>? coreLinesSince = null)
    {
        _coreLinesSince = coreLinesSince ?? (_ => Array.Empty<string>());
        _root = root; _marks = new(Path.Combine(root, "service-marks.json")); _ways = new(Path.Combine(root, "intake-way")); _enabled = enabled; _log = log ?? (_ => { }); _now = nowMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); if (!_enabled) _log("[client-report] off (a Dev build or a test run): nothing is written or sent");
        _app = new AppIdentity(AppName, SafeVersion(appVersion), Platform); _queue = new ReportQueue(Path.Combine(root, "queue.jsonl"));
        // «-2»: vpnbot's v2 (2026-11-19 19:37 UTC) no longer places a v1 value in any network, so one kept by an older version is left behind and a fresh one is asked (the value itself stays opaque)
        _tokens = new ReportContract.NetworkTokenCache(Path.Combine(root, "network-token-2")); _ingest = new IngestHostCache(Path.Combine(root, "ingest-hosts")); _random = random ?? Random.Shared; _tunnelProxyPort = tunnelProxyPort; _directIsDirect = directIsDirect ?? (() => true);
        _transport = transport ?? new HttpReportTransport(); _probe = probe; _flowProbe = flowProbe ?? (port => ReportProbes.MeasureFlowAsync(port)); _noDataProbe = noDataProbe; _relayCheck = relayCheck ?? (async r => await ReportProbes.RelayHealthAsync(r, ReportProbes.HttpsEndpoints, RelayCheckWait));
        _context = context ?? (() => new AttemptDetails()); _serverAddress = serverAddress ?? (_ => null); _appErrors = new AppErrors.Store(Path.Combine(root, "app-errors.json"), _now); _errorGroups = new ErrorGroupStore(Path.Combine(root, "error-groups.json"), _now);
    }

    static string SafeVersion(string? version) { var cleaned = new string((version ?? "").Where(c => (c < 128 && char.IsLetterOrDigit(c)) || c is '.' or '+' or '-').ToArray()); cleaned = cleaned.Length > 32 ? cleaned[..32] : cleaned; return cleaned.Length > 0 ? cleaned : "0"; }

    // ---- entry points (any thread; work goes to the thread pool) ----

    /// One finished attempt; `relay` asks for the VLESS probe before the verdict. A report is written only for a server of the service; the path check and the notice work for any server.
    public Task OnAttempt(ServerRef? reference, string scheme, ReportContract.AttemptFacts facts, long elapsedMs, long attemptedAtMs, Relay? relay = null, ProbeTarget? target = null, int attempt = 0, string name = "", object? warp = null,
        string keyFp = "", string? startError = null, bool running = false, Func<Task<Kvn.Cores.EntryHeard?>>? entry = null)
    {
        if (reference is null && (facts.Succeeded || facts.Cancelled) && relay is null) { if (facts.Succeeded) ClearFailure(); return Task.CompletedTask; }
        return Spawn(() => AttemptAsync(reference, scheme, facts, elapsedMs, attemptedAtMs, relay, target, attempt, name, warp, keyFp, startError ?? "", running, entry));
    }

    static string LineKey(ServerRef? reference, ProbeTarget? target) => reference is not null ? $"{reference.ServerId}|{reference.Via}" : "foreign|" + (target?.Host ?? "");

    /// The failed attempt this one follows, if it was on another line less than `PrevLinkMs` before; a failure becomes the one the next attempt follows.
    string PrevFor(string line, long attemptedAtMs, string? failedId = null)
    {
        lock (_lock)
        {
            var prev = _lastFailure is { } f && f.Line != line && attemptedAtMs - f.At is >= 0 and <= PrevLinkMs ? f.Id : "";
            if (failedId is not null) _lastFailure = (failedId, line, attemptedAtMs);
            return prev;
        }
    }

    /// The phones that used this PC's VPN in the last 24 hours while sharing is on, null while it is off (owner 2026-12-17; the field rides on every record that carries the key, so a connection and every attempt after it refresh it).
    public Func<int?>? SharedDevicesNow { get; set; }

    /// The v4 facts of a record (empty while vpnbot does not admit them).
    LineFacts LineOf(ProbeTarget? target, string keyFp, string prev, string coreErr, Notice? notice = null, bool running = false, AttemptBlock? attempt = null)
    {
        if (!ReportChecks.V4Live) return new LineFacts(); string? used = null;
        if (target is not null) { used = ReportProbes.LiteralAddress(target.Host); if (used is null) try { used = _serverAddress(target.Host); } catch (Exception) { used = null; } }
        int? shared = ReportChecks.SharedDevicesLive && keyFp.Length > 0 ? SharedDevicesNow?.Invoke() : null;
        return new LineFacts(keyFp, IpFamilyOf.Address(used), prev, coreErr, notice?.Code ?? "", notice is { Code: not FailureNotice.None } ? notice.Stage : "", shared is { } n ? Math.Clamp(n, 0, ReportContract.MaxSharedDevices) : null, ReportChecks.PhaseLive ? (running ? LineFacts.Running : LineFacts.Start) : "", ReportChecks.AttemptLive && attempt is { IsEmpty: false } ? attempt : null);
    }

    /// A new connection attempt: the previous failure leaves the notice.
    /// `keepPrevious`: the app left the failed line by itself and tries the next one (owner order 2026-12-03): the failure stays on screen, and vpnbot's verdict still replaces its neutral line, until this attempt succeeds or fails.
    public void BeginAttempt(int attempt, bool keepPrevious = false) { if (keepPrevious) return; bool cleared = false; lock (_failureLock) { if (_failure is not null && _failure.Attempt != attempt) { _failure = null; cleared = true; } } if (cleared) FailureChanged?.Invoke(null); }

    /// The «Отправить отчёт» button: a failure without a report yet is written and the queue is sent now. The result arrives through `FailureChanged`.
    public Task ForceReport()
    {
        var pending = _failure; if (pending is null || (pending.Ref is null && ForeignOf(pending) is null)) return Task.CompletedTask;
        pending.Status = SendStatus.Sending; Publish(pending);
        return Spawn(async () =>
        {
            try { if (pending.Record is null) pending.Record = WriteFailure(pending, flush: false); _stoppedUntilNext = false; await FlushAsync(wait: true); }
            finally { pending.Status = StatusOf(pending); _log($"[client-report] report by button: {(pending.Status == SendStatus.Sent ? "sent" : "queued")}"); Publish(pending); }
        });
    }

    public Task Flush() => _stoppedUntilNext || !_enabled ? Task.CompletedTask : Spawn(() => FlushAsync());

    /// Ask `GET /v1/network` now: app start, the start of a connection, after a disconnect. Straight, past our own TUN too.
    public Task PrefetchToken() => !_enabled || !_tokens.NeedsRefresh(_now()) ? Task.CompletedTask : Spawn(RefreshTokenAsync);

    async Task Spawn(Func<Task> work) { try { await Task.Run(work); } catch (Exception e) { _log($"[client-report] failed: {e.GetType().Name}"); } }   // never let a report break the app

    // ---- work ----

    /// The longest the VLESS check may take: every address of it in turn.
    static readonly long RelayCheckMs = (long)RelayCheckWait.TotalMilliseconds * ReportProbes.HttpsEndpoints.Count(); static TimeSpan RelayCheckWait => TimeSpan.FromSeconds(10);

    async Task AttemptAsync(ServerRef? reference, string scheme, ReportContract.AttemptFacts facts, long elapsedMs, long attemptedAtMs, Relay? relay, ProbeTarget? target, int attempt, string name, object? warp, string keyFp, string startError, bool running, Func<Task<Kvn.Cores.EntryHeard?>>? entry = null)
    {
        bool udp = ReportChecks.IsUdpScheme(scheme); Relay? noData = null; Check? health = null;
        if (relay is not null)
        {
            var started = Environment.TickCount64; var result = await _relayCheck(relay); long waited = Environment.TickCount64 - started; elapsedMs += waited; bool passed = result == ReportChecks.Answered;
            // Until 1.0.39 the facts were made anew here and lost what stood around the attempt: no VLESS start of Windows had it (the server side found it on 2026-12-31).
            var heard = entry is null ? null : await entry(); var around = (facts.Attempt ?? new AttemptBlock()) with { LimitMs = facts.Attempt?.LimitMs ?? RelayCheckMs };
            if (heard is { } h) around = around with { EntryAnswerMs = h.AnswerMs is { } ms ? Math.Min(ms, ReportContract.MaxElapsedMs) : null, FirstDataMs = passed ? Math.Min(h.SinceMs, ReportContract.MaxElapsedMs) : null, Steps = ReportChecks.EntryStepsLive && h.Hello is { } hello ? EntrySteps.OfCore(h.Steps, EntrySteps.KindOf(hello)) : EntrySteps.None };
            facts = new ReportContract.AttemptFacts(Succeeded: passed, TrafficFailed: !passed, Attempt: around); noData = passed ? null : relay; if (!passed) health = new Check(result, Math.Min(waited, ReportChecks.MaxCheckMs));
            _log($"[client-report] VLESS check through the server: {(passed ? "passed" : "no answer")}");
        }
        facts = facts with { UdpTransport = udp };
        if (facts.Cancelled || facts.Succeeded)
        {
            var found = new Dictionary<string, Check>();
            if (facts.Succeeded) { var flow = await CheckFlow(target); if (flow is not null) found["flow"] = flow; ClearFailure(); }
            if (reference is not null) Write(reference, ReportContract.OutcomeOf(facts), elapsedMs, attemptedAtMs, Details(target, null, warp), carrier: CarrierOf(target, scheme), coreCode: "", found: found,
                line: LineOf(target, keyFp, facts.Succeeded ? PrevFor(LineKey(reference, target), attemptedAtMs) : "", "", attempt: facts.Attempt));
            return;
        }
        var pending = new Pending(attempt, reference, scheme ?? "", facts, elapsedMs, attemptedAtMs, target, name) { Relay = noData, Warp = warp, KeyFp = keyFp, StartError = startError, Running = running };
        pending.PrevReportId = PrevFor(LineKey(reference, target), attemptedAtMs, pending.ReportId);
        if (health is not null && ReportContract.AttemptCoreCode(facts).Length == 0) pending.Checks[ReportChecks.Health] = health;   // a fact the app already has (vpnbot 2026-11-20): it costs no traffic, so no rarity limit; it goes with the first copy
        await OnFailure(pending);
    }

    async Task OnFailure(Pending pending)
    {
        lock (_failureLock) _failure = pending; Publish(pending); var target = pending.Target; bool direct = _directIsDirect();
        bool noData = pending.Relay is not null && _noDataProbe is not null && target is not null && ProbeSlot(target);
        bool path = pending.Relay is null && target is not null && _probe is not null && direct && ReportProbes.NeedsPathCheck(ReportContract.AttemptCoreCode(pending.Facts)) && ProbeSlot(target);
        // Completion (vpnbot «completion live» 2026-11-19): the core's part goes at once, so the panel sees the failure without waiting for the probes and the attempt is placed in the network it was made from; the same report whole follows after the check.
        pending.Record = WriteFailure(pending, complete: noData || path ? false : null); pending.Status = StatusOf(pending); Publish(pending);
        if (noData)
        {
            // the tunnel was up and carried nothing: the path to the server is proven, only the no-data probes say more (owner 2026-11-19: no probe that cannot change the answer)
            pending.Checking = true; Publish(pending);
            try { foreach (var kv in await _noDataProbe!.RunAsync(pending.Relay!, direct)) pending.Checks[kv.Key] = kv.Value; } catch (Exception e) { _log($"[client-report] no-data check failed: {e.GetType().Name}"); }   // a probe never breaks a report
        }
        else if (path)
        {
            // in TUN mode a "direct" socket follows the user's routing: the probes would test the VPN, not the path
            pending.Checking = true; Publish(pending); PathFacts facts;
            try { facts = await _probe!.RunAsync(target!, KnownAddress(target!)); } catch (Exception e) { _log($"[client-report] path check failed: {e.GetType().Name}"); facts = PathFacts.Empty; }
            foreach (var kv in facts.Checks) pending.Checks[kv.Key] = kv.Value; pending.ProbedAddress = facts.ProbedAddress;
            if (new[] { "control_front", "control_neutral" }.Any(k => facts.Checks.TryGetValue(k, out var c) && c.R == ReportChecks.Answered)) try { InternetProven?.Invoke(); } catch (Exception) { }
            if (facts.ProbedAddress is not null) TakeSlot(_probedAt, "ip:" + facts.ProbedAddress, PathCheckPerServerMs);
        }
        if (pending.Checking)
        {
            pending.Checking = false; pending.Checked = true; _log($"[client-report] path check -> {Summary(pending.Checks)}");
            // everything that can be sent goes by itself (owner 2026-11-19: «send everything we possibly can automatically, even without the button»); a server of the user's own goes in full (address, port, protocol, name)
            if (pending.Record is { } first) pending.Record = WriteFailure(pending, complete: true, reportId: first.ReportId);
        }
        pending.Status = StatusOf(pending); Publish(pending);
    }

    AttemptRecord? WriteFailure(Pending p, bool flush = true, bool? complete = null, string reportId = "")
    {
        var foreign = p.Ref is null ? ForeignOf(p) : null; if (p.Ref is null && foreign is null) return null; if (foreign is not null) _foreignGate.Failed(foreign.Protocol);
        // the core's error class: what it printed from the start of the attempt on (the no-data check's own flow included), the start's error last
        var coreErr = ReportChecks.V4Live ? CoreErrClass.Of(_coreLinesSince(p.AttemptedAtMs).Concat(p.StartError.Length > 0 ? new[] { p.StartError } : Array.Empty<string>())) : "";
        return Write(p.Ref, Outcome.Failed, p.ElapsedMs, p.AttemptedAtMs, Details(p.Target, p.ProbedAddress, p.Warp), foreign: foreign, flush: flush, carrier: CarrierOf(p.Target, p.Scheme), coreCode: ReportContract.AttemptCoreCode(p.Facts), found: p.Checks, complete: complete,
            reportId: reportId.Length > 0 ? reportId : p.ReportId, line: LineOf(p.Target, p.KeyFp, p.PrevReportId, coreErr, ReportChecks.V4Live ? NoticeOf(p) : null, p.Running, p.Facts.Attempt));
    }

    static string CarrierOf(ProbeTarget? target, string scheme) => target is not null ? target.Carrier : ReportChecks.CarrierOf(scheme);
    string? KnownAddress(ProbeTarget target) { try { return _serverAddress(target.Host); } catch (Exception) { return null; } }   // the address the start itself used: then no DNS probe is needed

    /// At most one check per install in `PathCheckPerInstallMs` and per server host and server IP in `PathCheckPerServerMs` (rows sharing an IP, e.g. «через Россию», share it).
    bool ProbeSlot(ProbeTarget target)
    {
        var address = ReportProbes.LiteralAddress(target.Host) ?? KnownAddress(target); var keys = new List<(string, long)> { ("install", PathCheckPerInstallMs), ("host:" + target.Host, PathCheckPerServerMs) }; if (address is not null) keys.Add(("ip:" + address, PathCheckPerServerMs));
        var now = _now(); lock (_lock) { if (keys.Any(k => _probedAt.TryGetValue(k.Item1, out var at) && now - at < k.Item2)) return false; }
        foreach (var (key, interval) in keys) TakeSlot(_probedAt, key, interval); return true;
    }

    /// `flow` after a success: at most once per server per `FlowCheckPerServerMs`, TCP lines only.
    async Task<Check?> CheckFlow(ProbeTarget? target)
    {
        if (target is null || target.Carrier != "tcp" || _probe is null || !TakeSlot(_flowCheckedAt, target.Host, FlowCheckPerServerMs)) return null;
        var port = _tunnelProxyPort(); Check? flow; try { flow = await _flowProbe(port is > 0 ? port : null); } catch (Exception) { flow = null; }
        _log("[client-report] flow check -> " + (flow is not null ? $"{flow.R}, {flow.B} B, {flow.Ms} ms" : "not run")); return flow;
    }

    bool TakeSlot(Dictionary<string, long> stamps, string key, long intervalMs)
    {
        var now = _now(); lock (_lock) { if (stamps.TryGetValue(key, out var last) && now - last < intervalMs) return false; foreach (var stale in stamps.Where(kv => now - kv.Value >= PathCheckPerServerMs).Select(kv => kv.Key).ToList()) stamps.Remove(stale); stamps[key] = now; return true; }
    }

    ForeignServer? ForeignOf(Pending p) => p.Target is null ? null : ReportContract.ForeignOf(p.Target.Host, p.Target.Protocol.Length > 0 ? p.Target.Protocol : p.Scheme, p.Name);

    /// The report's details: the common part from `context` and this server's address, port, transport.
    AttemptDetails Details(ProbeTarget? target, string? probedAddress, object? warp = null)
    {
        AttemptDetails baseDetails; try { baseDetails = _context(); } catch (Exception) { baseDetails = new AttemptDetails(); }
        if (target is null) return ReportContract.Cleaned(baseDetails);
        string? noted; try { noted = _serverAddress(target.Host); } catch (Exception) { noted = null; }
        return ReportContract.Cleaned(baseDetails with { ServerIp = ReportProbes.LiteralAddress(target.Host) ?? noted ?? probedAddress, Port = target.Port, Transport = target.Transport, Security = target.Security });
    }

    SendStatus StatusOf(Pending p)
    {
        if (p.Record is null) return p.Ref is null && ForeignOf(p) is null ? SendStatus.NotOurs : SendStatus.Available;
        var line = ReportContract.QueueLine(p.Record); return _queue.Pending(_now()).Any(r => ReportContract.QueueLine(r) == line) ? SendStatus.Queued : SendStatus.Sent;
    }

    void Publish(Pending p)
    {
        if (!ReferenceEquals(_failure, p)) return; ServerVerdict? verdict; lock (_lock) verdict = p.Record is not null && _verdicts.TryGetValue(p.Record.ReportId, out var v) ? v : null;
        string? text, detail; if (verdict is not null) { text = verdict.Text; detail = verdict.Detail; } else if (p.Record is not null && !p.Checking) { text = WaitingText; detail = null; } else { text = null; detail = null; }
        FailureChanged?.Invoke(new FailureReport(p.Attempt, p.Checking, text, detail, p.Status, p.Name, NoticeOf(p, verdict)));
    }

    Notice NoticeOf(Pending p, ServerVerdict? verdict = null)
    {
        if (verdict is null) lock (_lock) verdict = p.Record is not null && _verdicts.TryGetValue(p.Record.ReportId, out var v) ? v : null;
        return FailureNotice.Of(p.Name, p.Facts, p.Checks, verdict?.Text);
    }

    void ClearFailure() { bool had; lock (_failureLock) { had = _failure is not null; _failure = null; } if (had) FailureChanged?.Invoke(null); }

    AttemptRecord? Write(ServerRef? reference, Outcome outcome, long elapsedMs, long attemptedAtMs, AttemptDetails? details = null, ForeignServer? foreign = null, bool flush = true, string carrier = "tcp", string coreCode = "", Dictionary<string, Check>? found = null, bool? complete = null, string reportId = "", LineFacts? line = null)
    {
        if ((reference is null && foreign is null) || !_enabled) return null;
        if (_tokens.NeedsRefresh(_now()) && _now() - Interlocked.Read(ref _tokenFailedAt) >= TokenRetryMs) RefreshTokenAsync().GetAwaiter().GetResult();   // a refresh that failed is not repeated for every report: on a network where the ingest is silent each one would wait for all the names
        var record = new AttemptRecord(reference?.ServerId ?? "", reference?.Product ?? "", outcome, "", "", Math.Max(0, Math.Min(elapsedMs, ReportContract.MaxElapsedMs)), attemptedAtMs, _tokens.Current(_now()), foreign, ReportContract.Cleaned(details ?? new AttemptDetails()),
            reportId.Length > 0 ? reportId : ReportContract.NewReportId(), reference?.Via ?? "", ReportChecks.Carriers.Contains(carrier) ? carrier : "tcp", ReportChecks.CoreCodeOf(coreCode), ReportChecks.Ordered(found ?? new Dictionary<string, Check>()), complete, line is { IsEmpty: false } ? line : null);
        _queue.Add(record);
        var who = reference is not null ? $"{reference.Product}/{reference.ServerId}" + (reference.Via.Length > 0 ? $" via {reference.Via}" : "") : $"foreign {foreign?.Protocol}"; var code = record.CoreCode.Length > 0 ? " " + record.CoreCode : ""; var part = complete switch { false => ", first copy", true => ", completion", _ => "" };
        _log($"[client-report] {who} {outcome.ToString().ToLowerInvariant()}{code}, {record.ChecksOrEmpty.Count} checks{part}, queued {_queue.Size()}");
        if (flush) { _stoppedUntilNext = false; _ = Flush(); }
        return record;
    }

    async Task FlushAsync(bool wait = false)
    {
        if (!_enabled) return;
        // a request that arrives while a pass runs is never dropped: the holder repeats the pass once it lets go (the request may have come after the pass read the queue for the last time)
        await _flushGate.RunAsync(FlushPassAsync, wait);
    }

    async Task FlushPassAsync()
    {
        while (true)
        {
            var installId = InstallId(); var batch = ReportContract.TakeBatch(_queue.Pending(_now()), ReportContract.MaxBatch, IngestHosts.MaxBodyBytes, records => Encoding.UTF8.GetByteCount(ReportContract.BatchJson(installId, _app, records, ReportContract.SentDirect)));
            if (batch.Count == 0) { await FlushAppErrorsAsync(); await FlushErrorGroupsAsync(); await FlushLineFactsAsync(); await FlushComplaintsAsync(); return; }
            // a refused batch is split until the refused reports stand alone: the good ones are never lost
            var stopped = await DeliverAsync(batch, SendCorrectedAsync, Resolved); if (stopped is null) continue; _stoppedUntilNext = stopped == SendAction.KeepAndStop; return;
        }
    }

    /// `ReportContract.Deliver` with asynchronous sends (the split rules are the same).
    static async Task<SendAction?> DeliverAsync<T>(IReadOnlyList<T> batch, Func<IReadOnlyList<T>, Task<SendAction>> send, Action<IReadOnlyList<T>, SendAction> resolved, int[]? budget = null)
    {
        budget ??= new[] { ReportContract.SplitBudget }; var action = await send(batch);
        if (action == SendAction.Remove || (action == SendAction.Drop && (batch.Count == 1 || budget[0] < 2))) { resolved(batch, action); return null; }
        if (action != SendAction.Drop) return action; budget[0] -= 2; int half = batch.Count / 2;
        foreach (var part in new[] { batch.Take(half).ToList(), batch.Skip(half).ToList() }) { var stopped = await DeliverAsync(part, send, resolved, budget); if (stopped is not null) return stopped; }
        return null;
    }

    void Resolved(IReadOnlyList<AttemptRecord> part, SendAction action) { _queue.Remove(part); if (action == SendAction.Drop) _log($"[client-report] the ingest refused {part.Count} report(s), removed"); }

    /// An app error not about any server (crash, start without a server, subscription, update, permission, storage): a code and, for a crash, frames - never a message, path, address or URL. Goes with the next send. Written at once (a crash may end the
    /// process); sent from a background thread.
    public void OnAppError(AppError error, long? atMs = null)
    {
        if (!_enabled) return; AttemptDetails details; try { details = _context(); } catch (Exception) { details = new AttemptDetails(); }
        var record = _appErrors.Add(error, error.Version.Length > 0 ? SafeVersion(error.Version) : _app.Version, _tokens.Current(_now()), details, atMs); if (record is null) return;
        _log($"[client-report] app error {error.Code} ({error.Step}), times: {record.Count}"); _stoppedUntilNext = false; _ = Flush();
    }

    readonly ErrorGroupStore _errorGroups;
    /// Error signatures of a closed window (app_error schema 2): kept on disk and sent with the next pass while the intake takes them (ErrorSignatures.Live); one window is one call.
    /// `version`: the version they happened in, when it was an earlier one.
    public void OnErrorGroups(IReadOnlyList<ErrorGroup> groups, string version = "")
    {
        if (!_enabled || groups.Count == 0) return; _errorGroups.Add(groups, version.Length > 0 ? SafeVersion(version) : _app.Version);
        _log($"[client-report] error signatures: {groups.Count} group(s), {groups.Sum(g => g.Count)} event(s), waiting {_errorGroups.Size()}"); if (ErrorSignatures.Live) { _stoppedUntilNext = false; _ = Flush(); }
    }

    async Task FlushErrorGroupsAsync()
    {
        if (!ErrorSignatures.Live) return;
        while (true)
        {
            // one connection stays under the freeze of the filter (IngestHosts.MaxBodyBytes): a batch is as many signatures as fit it compressed
            var installId = InstallId(); var due = ReportContract.TakeBatch(_errorGroups.Due(ErrorSignatures.PerBatch), ErrorSignatures.PerBatch, IngestHosts.MaxBodyBytes, part => ErrorSignatures.Body(part, installId, AppName, Platform, "direct", "", 0).Length); if (due.Count == 0) return;
            var stopped = await DeliverAsync<ErrorGroupStore.Pending>(due, part => SendCorrectedAsync(part, SendErrorGroupsOnceAsync), (part, action) => { _errorGroups.Sent(part); if (action == SendAction.Drop) _log($"[client-report] the ingest refused {part.Count} error signature(s), removed"); });
            if (stopped is null) continue; _stoppedUntilNext = stopped == SendAction.KeepAndStop; return;
        }
    }

    Task<SendAction?> SendErrorGroupsOnceAsync(IReadOnlyList<ErrorGroupStore.Pending> batch)
    {
        var installId = InstallId();
        return OverWays<SendAction>(async (via, port, host, ct) =>
        {
            var body = ErrorSignatures.Body(batch, installId, AppName, Platform, via, _tokens.Current(_now()), _clock.Applied());
            var (status, _, date) = await _transport.PostGzipAsync(host, body, port, ct); LearnClock(date); var action = ReportContract.AfterResponse(status); if (action == SendAction.TryOtherPath) return null;
            _log($"[client-report] error signatures {batch.Count}, {body.Length} B ({via}, {IngestHosts.DomainOf(host)}) -> HTTP {status}"); return action;
        });
    }

    readonly List<ILineFactRecord> _lineFacts = new(); readonly object _lineFactsLock = new();

    /// Destination networks the current line cannot reach while it reaches others (`ZeroDownTracker`). Only a line of our service; kept in memory (an hour-old observation is not worth a file) and sent with the reports.
    public void OnZeroDown(ServerRef line, string keyFp, IReadOnlyList<ZeroDownFact> facts, int aliveDests, int windowSec)
    {
        if (!_enabled || !ReportChecks.ZeroDownLive || facts.Count == 0) return;
        var record = new ZeroDownRecord(ReportContract.NewReportId(), line, keyFp, "", _now(), windowSec, Math.Clamp(aliveDests, 1, 1000), facts.Take(ZeroDownTracker.MaxFacts).ToList(), _app.Version, _tokens.Current(_now()));
        if (!record.IsValid) return;
        KeepLineFact(record);
        _log($"[client-report] zero_down: {facts.Count} network(s) silent on the line, {aliveDests} other destination(s) answer"); _stoppedUntilNext = false; _ = Flush();
    }

    /// The speed and the answers of the YouTube cache nodes on one line during a window (`VideoNodeTracker`). Only a line of our service.
    public void OnVideoNodes(ServerRef line, string keyFp, VideoNodesWindow window)
    {
        if (!_enabled || !ReportChecks.VideoNodesLive) return;
        var record = new VideoNodesRecord(ReportContract.NewReportId(), line, keyFp, _now(), window.WindowSec, window.Nodes, _app.Version, _tokens.Current(_now()));
        if (!record.IsValid) return;
        KeepLineFact(record); _log($"[client-report] video_nodes: {window.Nodes.Count} node(s), {window.Nodes.Sum(n => n.Requests)} request(s), {window.Nodes.Sum(n => n.Unanswered)} without an answer"); _stoppedUntilNext = false; _ = Flush();
    }

    /// The numbers of UDP over one NaiveProxy line during a window (`UdpHourTracker`). Only a line of our service.
    public void OnUdpHour(ServerRef line, string keyFp, UdpHourWindow window)
    {
        if (!_enabled || !ReportChecks.UdpHourLive) return; string network; try { network = _context().NetworkType ?? ""; } catch (Exception) { network = ""; }
        var record = new UdpHourRecord(ReportContract.NewReportId(), line, keyFp, _now(), window, UdpHourRecord.Networks.Contains(network) ? network : "other", _app.Version, _tokens.Current(_now()));
        if (!record.IsValid) return;
        KeepLineFact(record); _log($"[client-report] udp_hour: {window.Numbers.Opened} socket(s), {window.Numbers.Failed} not opened, round trip {(window.Numbers.Rtts.Count > 0 ? window.Numbers.Rtts.Order().ElementAt(window.Numbers.Rtts.Count / 2) + " ms" : "-")}"); _stoppedUntilNext = false; _ = Flush();
    }

    /// The short breaks of one line during a window (`LinePausesTracker`). Only a line of our service.
    public void OnLinePauses(ServerRef line, string keyFp, string transport, LinePausesWindow window)
    {
        if (!_enabled || !ReportChecks.LinePausesLive) return; string network; try { network = _context().NetworkType ?? ""; } catch (Exception) { network = ""; }
        var record = new LinePausesRecord(ReportContract.NewReportId(), line, keyFp, _now(), window, transport, UdpHourRecord.Networks.Contains(network) ? network : "other", _app.Version, _tokens.Current(_now()));
        if (!record.IsValid) return;
        KeepLineFact(record); _log($"[client-report] line_pauses: {window.Pauses.Count} break(s) in {window.Pauses.WatchedSec} s of sending"); _stoppedUntilNext = false; _ = Flush();
    }

    readonly ForeignConnectedGate _foreignGate = new();

    /// A server of the person's own carried data (`ServerProof`): the protocol and the version of the app, nothing about the server.
    public void OnForeignConnected(string protocol)
    {
        if (!_enabled || !ReportChecks.ForeignConnectedLive) return; var record = new ForeignConnectedRecord(ReportContract.NewReportId(), protocol, _now(), _app.Version);
        if (!record.IsValid || !_foreignGate.Take(protocol, _now())) return;
        KeepLineFact(record); _log($"[client-report] foreign_connected: {protocol}, no address and no name"); _stoppedUntilNext = false; _ = Flush();
    }

    // ---- what the service says about its lines, and the person's own complaints (owner 2026-12-25) ----

    readonly LineMarksBook _marks; long _marksDueAt; int _askingMarks; const long MarksRetryMs = 60_000; ComplaintQueue? _complaints; ComplaintQueue Complaints => _complaints ??= new ComplaintQueue(Path.Combine(_root, "complaints.jsonl"));
    readonly Dictionary<string, ComplaintState> _complaintStates = new();
    /// The marks may have changed (any thread).
    public event Action? LinesChanged;
    /// One complaint moved on: its report id and where it is (any thread).
    public event Action<string, ComplaintState>? ComplaintChanged;
    /// What the service says about a line of ours now; null = nothing.
    public LineState? LineStateOf(ServerRef line) => _marks.StateOf(line, _now());
    public bool LinesLive => _enabled && ReportChecks.LineMarksLive;

    /// The server list is on the screen: asked again when the copy is older than 10 to 15 minutes.
    public Task AskLines() => !LinesLive || _now() < Volatile.Read(ref _marksDueAt) || Interlocked.Exchange(ref _askingMarks, 1) == 1 ? Task.CompletedTask : Spawn(AskLinesAsync);

    async Task AskLinesAsync()
    {
        try
        {
            if (await RaceAsync() is not null) { _ = OnNetwork(sameNetwork: true); return; }
            // neither our names nor the VPN: the public copy beside the feed of names, the same marks without a word about the person
            bool copied = await OverRoads(LineMarksBook.Copies, (_, text) => _marks.OnCopy(Encoding.UTF8.GetString(text), _now()) ? "copy" : null) is not null;
            Volatile.Write(ref _marksDueAt, _now() + (copied ? LineMarksBook.AskAgainMs + _random.NextInt64(LineMarksBook.AskSpreadMs) : MarksRetryMs)); _log($"[client-report] marks of the servers: {(copied ? "from the copy" : "no answer")}");
            if (copied) LinesChanged?.Invoke(); if (_ingest.FeedDue(_now(), nothingAnswered: true)) await RefreshFeedAsync();
        }
        finally { Volatile.Write(ref _askingMarks, 0); }
    }

    /// The marks of the last run, up to a day old: without a network after a restart the list still says what was known.
    public Task RestoreLines() => !LinesLive ? Task.CompletedTask : Spawn(() => { if (_marks.Restore()) LinesChanged?.Invoke(); return Task.CompletedTask; });

    long _wokenAt;
    /// A network came up, the VPN connected, or the intake answered: what waits on disk goes now, not with the next start (owner 2026-12-25). Called by events, looks at two short files, does nothing when nothing waits.
    public Task OnNetwork(bool sameNetwork = false)
    {
        if (!sameNetwork) _ways.Forget(); long now = _now(); if (!_enabled || _stoppedUntilNext || now - Volatile.Read(ref _wokenAt) is >= 0 and < 5_000) return Task.CompletedTask; Volatile.Write(ref _wokenAt, now);
        return Spawn(async () => { if ((LinesLive && Complaints.Pending(_now()).Count > 0) || _queue.Pending(_now()).Count > 0) await FlushAsync(); });
    }

    /// The person says what is wrong with a line of our service. On disk before it is sent; the way of it comes with `ComplaintChanged`. Null = not a complaint of the contract.
    public string? Complain(ServerRef line, string problem, string resource, string words, bool connected, int? pingMs, int? speedKbit, string keyFp)
    {
        if (!LinesLive) return null; long at = _now();
        var record = new ComplaintRecord(ReportContract.NewReportId(), line, at, problem, resource, resource == ComplaintRecord.OtherResource ? ComplaintRecord.CleanWords(words) : "", connected, pingMs is > 0 ? pingMs : null, speedKbit is > 0 ? speedKbit : null, keyFp, "", _app.Version, _tokens.Current(at));
        return KeepComplaints(new[] { record }, $"complaint about a server written: {problem}{(resource.Length > 0 ? "/" + resource : "")}").SingleOrDefault();
    }

    /// «Отправить в поддержку» of the history of breaks: one complaint for each line of ours. The ids for `ComplaintChanged`.
    public IReadOnlyList<string> SendBreaks(IReadOnlyList<BreaksOfLine> lines)
    {
        if (!LinesLive) return Array.Empty<string>(); long at = _now();
        var records = lines.Select(l => new ComplaintRecord(ReportContract.NewReportId(), l.Line, at, "losing", "", "", l.Connected, null, null, l.KeyFp, "", _app.Version, _tokens.Current(at), l.Breaks.Take(ComplaintRecord.MaxBreaks).ToList(), l.ShortPauses)).ToList();
        return KeepComplaints(records, $"the history of breaks written to be sent, servers: {records.Count}");
    }

    /// On disk first, then sent. The ids of those that fit the contract.
    IReadOnlyList<string> KeepComplaints(IReadOnlyList<ComplaintRecord> asked, string told)
    {
        var records = asked.Where(r => r.IsValid).ToList(); if (records.Count == 0) return Array.Empty<string>(); foreach (var r in records) SetComplaint(r.ReportId, ComplaintState.Sending);
        _ = Spawn(async () =>
        {
            try { foreach (var r in records) Complaints.Add(r); _log("[client-report] " + told); await _flushGate.RunAsync(FlushComplaintsAsync, true); }
            finally { foreach (var r in records) { bool waiting; lock (_lock) waiting = _complaintStates.TryGetValue(r.ReportId, out var s) && s == ComplaintState.Sending; if (waiting) SetComplaint(r.ReportId, ComplaintState.Waiting); } }   // it is on disk and goes with the next connection
        });
        return records.Select(r => r.ReportId).ToList();
    }
    void SetComplaint(string id, ComplaintState state) { lock (_lock) { _complaintStates[id] = state; if (_complaintStates.Count > 32) _complaintStates.Remove(_complaintStates.Keys.First()); } ComplaintChanged?.Invoke(id, state); }

    async Task FlushComplaintsAsync()
    {
        if (!LinesLive) return; var waiting = Complaints.Pending(_now()).Take(AppErrorsPerBatch).Cast<ILineFactRecord>().ToList(); if (waiting.Count == 0) return;
        await DeliverAsync<ILineFactRecord>(waiting, part => SendCorrectedAsync(part, SendLineFactsOnceAsync), (part, action) =>
        {
            var ids = part.Cast<ComplaintRecord>().Select(r => r.ReportId).ToList(); Complaints.Remove(ids); foreach (var id in ids) SetComplaint(id, action == SendAction.Drop ? ComplaintState.Refused : ComplaintState.Accepted);
            if (action == SendAction.Drop) _log($"[client-report] the ingest refused {ids.Count} complaint(s), removed");
        });
    }

    void KeepLineFact(ILineFactRecord record) { lock (_lineFactsLock) { _lineFacts.Add(record); if (_lineFacts.Count > 32) _lineFacts.RemoveAt(0); } }

    async Task FlushLineFactsAsync()
    {
        // a record older than the intake takes (7 days) would refuse the whole batch: dropped here, with margin
        List<ILineFactRecord> waiting; lock (_lineFactsLock) { _lineFacts.RemoveAll(r => _now() - r.ObservedAtMs > 6L * 24 * 3600 * 1000); waiting = _lineFacts.ToList(); }
        foreach (var kind in waiting.GroupBy(r => r.Kind))
        {
            var stopped = await DeliverAsync<ILineFactRecord>(kind.Take(AppErrorsPerBatch).ToList(), part => SendCorrectedAsync(part, SendLineFactsOnceAsync), (part, action) => { lock (_lineFactsLock) foreach (var r in part) _lineFacts.Remove(r); if (action == SendAction.Drop) _log($"[client-report] the ingest refused {part.Count} {kind.Key} record(s), removed"); });
            if (stopped is not null) _stoppedUntilNext = stopped == SendAction.KeepAndStop;
        }
    }

    Task<SendAction?> SendLineFactsOnceAsync(IReadOnlyList<ILineFactRecord> batch)
    {
        var installId = InstallId();
        return OverWays<SendAction>(async (via, port, host, ct) =>
        {
            long offset = _clock.Applied(); var body = Encoding.UTF8.GetBytes(PyJson.Dumps(new JsonObject { ["reports"] = new JsonArray(batch.Select(r => (JsonNode)r.Json(installId, AppName, Platform, via, offset)).ToArray()) }, false));
            var (status, _, date) = await _transport.PostAsync(host, body, port, ct); LearnClock(date); var action = ReportContract.AfterResponse(status); if (action == SendAction.TryOtherPath) return null;
            _log($"[client-report] {batch[0].Kind} {batch.Count}, {body.Length} B ({via}, {IngestHosts.DomainOf(host)}) -> HTTP {status}"); return action;
        });
    }

    /// App errors after the reports, through the same names, clock and split; a stop leaves them for later.
    async Task FlushAppErrorsAsync()
    {
        while (true)
        {
            var due = _appErrors.Due(AppErrorsPerBatch); if (due.Count == 0) return;
            var stopped = await DeliverAsync<AppErrorRecord>(due, part => SendCorrectedAsync(part, SendAppErrorsOnceAsync), (part, action) => { _appErrors.Sent(part); if (action == SendAction.Drop) _log($"[client-report] the ingest refused {part.Count} app error(s), removed"); });
            if (stopped is null) continue; _stoppedUntilNext = stopped == SendAction.KeepAndStop; return;
        }
    }

    Task<SendAction?> SendAppErrorsOnceAsync(IReadOnlyList<AppErrorRecord> batch)
    {
        var installId = InstallId();
        return OverWays<SendAction>(async (via, port, host, ct) =>
        {
            long offset = _clock.Applied(); var body = Encoding.UTF8.GetBytes(PyJson.Dumps(new JsonObject { ["reports"] = new JsonArray(batch.Select(r => (JsonNode)AppErrors.RecordJson(installId, AppName, Platform, r, via, offset)).ToArray()) }, false));
            var (status, _, date) = await _transport.PostAsync(host, body, port, ct); LearnClock(date); var action = ReportContract.AfterResponse(status); if (action == SendAction.TryOtherPath) return null;
            _log($"[client-report] app errors {batch.Count}, {body.Length} B ({via}, {IngestHosts.DomainOf(host)}) -> HTTP {status}"); return action;
        });
    }

    /// A refusal right after the ingest's clock was first learnt is sent once more in its time.
    async Task<SendAction> SendCorrectedAsync<T>(IReadOnlyList<T> batch, Func<IReadOnlyList<T>, Task<SendAction?>>? once = null)
    {
        var one = once ?? (b => SendOnceAsync((IReadOnlyList<AttemptRecord>)b)); long used = _clock.Applied(); var action = await SendAsync(batch, one);
        if (action != SendAction.Drop || _clock.Applied() == used) return action;
        _log($"[client-report] the PC clock is {-_clock.Applied() / 1000} s off the ingest: resent in its time"); return await SendAsync(batch, one);
    }
    Task<SendAction> SendCorrectedAsync(IReadOnlyList<AttemptRecord> batch) => SendCorrectedAsync<AttemptRecord>(batch, null);

    /// Directly, then through the tunnel; up to `TriesPerPath` ingest names on each path. When no name answered, the feed of names is asked once and the send repeated.
    async Task<SendAction> SendAsync<T>(IReadOnlyList<T> batch, Func<IReadOnlyList<T>, Task<SendAction?>> once)
    {
        var action = await once(batch);
        if (action is null && _ingest.FeedDue(_now(), nothingAnswered: true) && await RefreshFeedAsync()) action = await once(batch);
        if (_ingest.FeedDue(_now(), nothingAnswered: false)) await RefreshFeedAsync();   // the names of the day are learnt after the send, never before it
        if (action is null) { _log($"[client-report] batch {batch.Count} not sent: no ingest name answered"); return SendAction.TryOtherPath; }
        return action.Value;
    }

    /// One part of a diagnostics upload, over the same hosts and routes as the reports (direct first, then through the tunnel); a host that does not answer, or answers 5xx, is skipped like for a batch.
    public async Task<(int? Status, string Reply, int? RetryAfter)> SendDiagnosticsPartAsync(byte[] gzipBody, CancellationToken ct = default) =>
        await OverWays<(int? Status, string Reply, int? RetryAfter)>(async (via, port, host, stop) =>
        {
            var (status, reply, retry) = await _transport.PostDiagnosticsAsync(host, gzipBody, port, stop); if (status is null or >= 500) return null;
            _log($"[diagnostics] part {gzipBody.Length} B ({via}, {IngestHosts.DomainOf(host)}) -> HTTP {status}"); return (status, reply is null ? "" : Encoding.UTF8.GetString(reply), retry);
        }, ct) ?? (null, "", null);

    readonly IntakeWays _ways; (bool Up, int Port) Tunnel() { var port = _tunnelProxyPort(); return port is > 0 ? (true, port.Value) : (!_directIsDirect(), 0); }   // port 0: a TUN session without a local HTTP inbound, a plain request is captured by the TUN itself
    static int? PortOf(string via, int tunnel) => via == ReportContract.SentTunnel ? tunnel : null;

    /// The one place every send to the intake goes through (reports, complaints, facts, diagnostics): by the way that answered a moment ago, or by the winner of a new race. The body itself is never raced, so nothing arrives twice. The step returns null when the way did not
    /// take it; then one more race. Null = nobody answered. Straight means past our own TUN too (`OwnTraffic`): with a dead line that is the only way out.
    async Task<T?> OverWays<T>(Func<string, int?, string, CancellationToken, Task<T?>> step, CancellationToken ct = default) where T : struct
    {
        for (int round = 0; round < 2; round++)
        {
            var tunnel = Tunnel(); var way = (round == 0 ? _ways.Proven(tunnel.Up, _now()) : null) ?? (await RaceAsync(ct))?.Way; if (way is null) return null;
            using (var one = CancellationTokenSource.CreateLinkedTokenSource(ct)) { one.CancelAfter(HttpReportTransport.Timeout); if (await step(way.Via, PortOf(way.Via, tunnel.Port), way.Host, one.Token) is { } answer) { _ways.Answered(way, _now()); return answer; } }
            _ways.Failed(way); NoteFailed(way.Via, way.Host); ct.ThrowIfCancellationRequested();
        }
        return null;
    }

    sealed record LinesReply(int Status, byte[]? Body, string? Tag, IntakeWay Way);

    /// The small question all the ways are raced with: the marks of the lines, usually «not changed» in under a kilobyte. The answer is kept.
    async Task<LinesReply?> RaceAsync(CancellationToken ct = default)
    {
        var tunnel = Tunnel(); var starts = _ways.Starts(tunnel.Up, _now(), HostOrder); var etag = _marks.Etag; var clock = System.Diagnostics.Stopwatch.StartNew();
        var reply = await IntakeWays.FirstAsync<LinesReply>(starts.Select(s => s.At).ToList(), IntakeWays.Race, async (number, stop) =>
        {
            var way = starts[number].Way; var (status, body, tag) = await _transport.GetLinesAsync(way.Host, etag, PortOf(way.Via, tunnel.Port), stop);
            return status is null or (>= 500 and not 503) ? null : new LinesReply(status.Value, body, tag, way);   // 503 is the service's own «I do not know now»; any other 5xx is a door in front of it
        }, number => NoteFailed(starts[number].Way.Via, starts[number].Way.Host), ct);
        if (reply is null) return null;
        _ways.Answered(reply.Way, _now()); bool changed = _marks.OnReply(reply.Status, reply.Body is null ? null : Encoding.UTF8.GetString(reply.Body), reply.Tag, _now()); Volatile.Write(ref _marksDueAt, _now() + LineMarksBook.AskAgainMs + _random.NextInt64(LineMarksBook.AskSpreadMs));
        _log($"[client-report] marks of the servers: HTTP {reply.Status} ({reply.Way.Via}, {IngestHosts.DomainOf(reply.Way.Host)}, {clock.ElapsedMilliseconds} ms)"); if (changed) LinesChanged?.Invoke(); return reply;
    }

    /// A page that is not ours (the feed of names, the public copy): both roads overlap too; `read` says whether it is the right one.
    Task<T?> OverRoads<T>(IReadOnlyList<string> urls, Func<string, byte[], T?> read) where T : class
    {
        var tunnel = Tunnel(); var roads = tunnel.Up ? new[] { ReportContract.SentDirect, ReportContract.SentTunnel } : new[] { ReportContract.SentDirect };
        var tries = urls.SelectMany((url, i) => roads.Select((via, road) => (At: (2 * i + road) * IntakeWays.OtherRoad, Via: via, Url: url))).OrderBy(t => t.At).ToList();
        return IntakeWays.FirstAsync<T>(tries.Select(t => t.At).ToList(), IntakeWays.Race, async (number, stop) => await _transport.GetAsync(tries[number].Url, PortOf(tries[number].Via, tunnel.Port), IngestHosts.MaxFeedBytes, stop) is { } text ? read(tries[number].Url, text) : null);
    }

    Task<SendAction?> SendOnceAsync(IReadOnlyList<AttemptRecord> batch)
    {
        var installId = InstallId();
        return OverWays<SendAction>(async (via, port, host, ct) =>
        {
            long offset = _clock.Applied(); Dictionary<string, long> sent; lock (_lock) sent = new(_sentOffsets); var body = Encoding.UTF8.GetBytes(ReportContract.BatchJson(installId, _app, batch, via, offset, sent));
            var (status, reply, date) = await _transport.PostAsync(host, body, port, ct); LearnClock(date); var action = ReportContract.AfterResponse(status); if (action == SendAction.TryOtherPath) return null;
            _log($"[client-report] batch {batch.Count}, {body.Length} B ({via}, {IngestHosts.DomainOf(host)}) -> HTTP {status}");
            if (action == SendAction.Remove) { NoteSentOffsets(batch, offset, sent); NoteVerdicts(batch, ReportContract.ParseReply(reply, batch.Count)); }
            return action;
        });
    }

    void NoteSentOffsets(IReadOnlyList<AttemptRecord> batch, long offset, Dictionary<string, long> sent)
    {
        lock (_lock) { foreach (var r in batch) if (r.ReportId.Length > 0) _sentOffsets[r.ReportId] = sent.TryGetValue(r.ReportId, out var o) ? o : offset; while (_sentOffsets.Count > 256) _sentOffsets.Remove(_sentOffsets.Keys.First()); }
    }

    /// Keep vpnbot's verdicts by report_id and show the one of the failure on the notice.
    void NoteVerdicts(IReadOnlyList<AttemptRecord> batch, List<ServerVerdict?> verdicts)
    {
        lock (_lock) { for (int i = 0; i < batch.Count; i++) if (verdicts[i] is not null && batch[i].ReportId.Length > 0) _verdicts[batch[i].ReportId] = verdicts[i]!; while (_verdicts.Count > 64) _verdicts.Remove(_verdicts.Keys.First()); }
        var pending = _failure;
        if (pending?.Record is not null) { ServerVerdict? v; lock (_lock) v = _verdicts.GetValueOrDefault(pending.Record.ReportId); if (v is not null) { _log($"[client-report] verdict: {v.Detail} ({v.Level}, {v.Confidence})"); pending.Status = StatusOf(pending); Publish(pending); } }
    }

    List<string> HostOrder(string via)
    {
        var now = _now(); HashSet<string> failed; lock (_lock) { foreach (var h in _failedHosts.Where(kv => now - kv.Value >= IngestHosts.FailedForMs).Select(kv => kv.Key).ToList()) _failedHosts.Remove(h); failed = _failedHosts.Keys.Where(k => k.StartsWith(via + "|", StringComparison.Ordinal)).Select(k => k[(via.Length + 1)..]).ToHashSet(); }   // a name closed on the straight way answers through the tunnel
        var names = IngestHosts.Order(_ingest.Hosts(), failed, list => { for (int i = list.Count - 1; i > 0; i--) { int j = _random.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); } });
        // Inside the VPN nobody cuts by name: the fixed one answers there best (measured on Android 2026-12-25: 1 s, the pool names 3 s on the same line).
        return via == ReportContract.SentTunnel && !failed.Contains(IngestHosts.Fixed) ? names.OrderBy(h => h == IngestHosts.Fixed ? 0 : 1).ToList() : names;
    }

    void NoteFailed(string via, string host) { lock (_lock) _failedHosts[via + "|" + host] = _now(); }
    void LearnClock(string? date) => _clock.Learn(ReportContract.DateHeaderMs(date), _now());

    /// Ingest names from the zapret-links feed (entry pages on script.google.com and the gist), directly, then through the tunnel. True when at least one name was learnt.
    async Task<bool> RefreshFeedAsync()
    {
        _ingest.NoteFeedAttempt(_now()); var learned = await OverRoads(IngestHosts.Feeds, (feed, text) => IngestHosts.ParseFeed(Encoding.UTF8.GetString(text)) is { Count: > 0 } hosts ? Tuple.Create(feed, hosts) : null);
        if (learned is null) { _log("[client-report] the feed of ingest names did not answer"); return false; }
        _ingest.Store(learned.Item2, _now()); _log($"[client-report] ingest names from the feed {new Uri(learned.Item1).Host}: {learned.Item2.Count}"); return true;
    }

    /// `GET /v1/network` only directly: through the tunnel the ingest would see the VPN server's network.
    async Task RefreshTokenAsync()
    {
        // A report never waits for a silent straight road (15 s a name until 1.0.22): the race finds the way first, and when the straight one is closed the token is asked beside the report, for the next one.
        if (_ways.Proven(Tunnel().Up, _now()) is null) await RaceAsync(); if (_ways.StraightClosed(_now())) _ = Spawn(FetchTokenAsync); else await FetchTokenAsync();
    }

    async Task FetchTokenAsync()
    {
        var hosts = HostOrder(ReportContract.SentDirect).Take(IngestHosts.TriesPerPath).ToList(); JsonNode? data = null;
        var text = await IntakeWays.FirstAsync<byte[]>(hosts.Select((_, i) => i * IntakeWays.NextName).ToList(), IntakeWays.Token, (n, stop) => _transport.GetAsync($"https://{hosts[n]}/v1/network?install_id={InstallId()}", null, 4096, stop), n => NoteFailed(ReportContract.SentDirect, hosts[n]));
        try { if (text is not null) data = JsonNode.Parse(Encoding.UTF8.GetString(text)); } catch (Exception e) when (e is JsonException or DecoderFallbackException) { }
        if (data is JsonObject o && o["network_token"] is JsonValue v && v.TryGetValue<string>(out var token) && ReportContract.IsNetworkToken(token)) { _tokens.Store(new ReportContract.NetworkToken(token, _now())); _log("[client-report] network token received"); } else Interlocked.Exchange(ref _tokenFailedAt, _now());
    }

    /// The install's id (32 hex, the one every report carries): shown to the person as a short code (`DiagnosticsUpload.ShortCode`) and sent with a diagnostics upload.
    public string InstallId()
    {
        lock (_lock)
        {
            var path = Path.Combine(_root, "install-id");
            try { var value = File.ReadAllText(path).Trim(); if (ReportContract.IsInstallId(value)) return value; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var fresh = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(); Directory.CreateDirectory(_root); File.WriteAllText(path, fresh); return fresh;
        }
    }

    /// The probes for the log: names, results and times, no addresses.
    static string Summary(Dictionary<string, Check> found) => found.Count == 0 ? "no probe" : string.Join(' ', ReportChecks.Ordered(found).Select(p => $"{p.Item1}={p.Item2.R}/{p.Item2.Ms}ms" + (p.Item2.B is not null ? $"/{p.Item2.B}B" : "")));
}

/// One pass at a time, and a request made while a pass runs is not lost: the holder runs the pass again after it lets go. Without this, a completion report written just after the running pass read the queue for the last time waited until the next unrelated flush.
public sealed class FlushGate
{
    readonly SemaphoreSlim _lock = new(1, 1); volatile bool _again;

    public async Task RunAsync(Func<Task> pass, bool wait = false)
    {
        if (!await _lock.WaitAsync(wait ? Timeout.Infinite : 0))
        {
            _again = true;                                      // the holder reads this after it lets go
            if (!await _lock.WaitAsync(0)) return;              // still held: it will; if it just let go, the pass is ours
        }
        while (true)
        {
            _again = false;
            try { await pass(); } finally { _lock.Release(); }
            if (!_again || !await _lock.WaitAsync(0)) return;  // nobody asked, or another caller already took the pass (it reads the queue after our release)
        }
    }
}
