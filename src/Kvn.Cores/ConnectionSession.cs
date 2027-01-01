using Kvn.Outage;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Cores;

public enum SessionState { Idle, Starting, Connected, Stopping, Failed }
public sealed record SessionEvent(DateTime At, string Kind, string Text);

/// A start or runtime failure with the redacted tail of the failing core's output.
public sealed class SessionException(string kind, string message, IReadOnlyList<string> tail, Exception? inner = null) : Exception(message, inner)
{
    public string Kind { get; } = kind; public IReadOnlyList<string> Tail { get; } = tail;
}

/// What the core knows about the first word of the entry: when it came (null: not yet), how long ago the watch began, the steps of the first connection as the core wrote them, and the fingerprint its TLS hello has (null: no TLS over TCP).
public sealed record EntryHeard(long? AnswerMs, long SinceMs, string Steps = "", string? Hello = null);

/// One connection: starts the native sidecar, then the sing-box front, waits for real readiness, and watches every core for the rest of the
/// session. Everything runs inside one job object, so no core outlives the app. Start is one async method with cancellation (no generator steps).
public sealed class ConnectionSession(CoreBundle bundle, string runtimeDirectory, BootstrapDns? dns = null) : IAsyncDisposable
{
    static readonly HashSet<string> SecretKeys = new() { "password", "pass", "private_key", "pre_shared_key", "header_protection_key", "publicKey", "shortId", "id", "obfs_password", "secret" };
    readonly List<ManagedProcess> _cores = new(); readonly SecretRedactor _redactor = new(); JobObject? _job; CancellationTokenSource? _watchCts;
    ManagedProcess? _xray; readonly List<string> _pruned = new(); readonly List<ManagedProcess> _helpers = new();
    /// Where the per-slot copies of the native cores live (`<core>-slot-<id>.exe`); null = the helpers run the bundle's executables themselves.
    public string? SlotHelperDirectory { get; set; }
    /// Pool servers the Xray core refused at the start (their outbound tags); they are not in the running pool.
    public IReadOnlyList<string> PrunedOutboundTags => _pruned;
    /// The control port of the core did not answer, so the core was restarted with the selected server alone: a switch needs a restart for the rest of the session.
    public bool SingleNodeXray { get; private set; }
    public SessionState State { get; private set; } = SessionState.Idle;
    public int SocksPort { get; private set; }
    public int HttpPort { get; private set; }
    /// The ports the APP's own checks use: the user-facing ports, or, with a password on those, the loopback inbounds that need none.
    public int InternalSocksPort { get; private set; }
    /// The core's control API (0 = none): the probe asks the core's own DNS through it.
    public int ClashApiPort { get; private set; }
    public int InternalHttpPort { get; private set; }
    /// The Wintun adapter name when the plan runs in TUN mode.
    public string? TunInterface { get; private set; }
    /// How long Windows took to remove the adapter after the stop; -1 = still there after the wait.
    public long TunGoneAfterMs { get; private set; }
    static readonly object TunGate = new(); static DateTime _lastTunStopUtc = DateTime.MinValue;
    /// A new TUN may start no earlier than this long after the previous one stopped (Python measured: no gap fails almost always, 4 s never).
    public static readonly TimeSpan TunRestartGap = TimeSpan.FromSeconds(4);
    public event Action<SessionEvent>? Event;
    public IReadOnlyList<string> Tail(int n = 30)
    { ManagedProcess[] cs; lock (_cores) cs = _cores.ToArray(); return cs.SelectMany(c => c.Log.Tail(n).Select(l => $"[{c.Name}] {l}")).TakeLast(n).ToList();
    }

    readonly RuntimeErrors.RepeatedNoticeFilter _notices = new(); readonly HashSet<string> _noticeEngines = new();
    /// A core's output line. Xray prints «The feature ... is deprecated» for every outbound of a pool: the first of a text goes to the log, the repeats are only counted (`FlushNoticeSummaries` says how many were hidden).
    void CoreLine(string engine, string line)
    {
        if (RuntimeErrors.IsDeprecationNotice(line)) { lock (_noticeEngines) _noticeEngines.Add(engine); if (!_notices.FirstTime(engine, line)) return; }
        else if (Journal is { } journal && RuntimeErrors.IsCoreErrorLine(line)) journal.Record(RuntimeErrors.CoreFailure(engine, "runtime", line));   // error evidence outside the bounded log (the support archive reads it)
        Emit("log", $"[{engine}] {line}");
    }
    /// The app-wide journal of core error lines (lives for the whole run, not for one connection); null in tests that do not look at it.
    public RuntimeErrors.Journal? Journal { get; set; }
    /// The «N repeats hidden» lines, after a start.
    public void FlushNoticeSummaries() { string[] engines; lock (_noticeEngines) engines = _noticeEngines.ToArray(); foreach (var engine in engines) foreach (var text in _notices.DrainSummary(engine)) Emit("log", text); }

    void Emit(string kind, string text) => Event?.Invoke(new SessionEvent(DateTime.Now, kind, _redactor.Redact(text)));

    static void CollectSecrets(JsonNode? node, SecretRedactor r)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o)
                {
                    if (SecretKeys.Contains(k) && v is JsonValue jv && jv.TryGetValue<string>(out var s)) r.Add(s);
                    else if (k == "secrets" && v is JsonArray list) { foreach (var item in list) if (item is JsonValue iv && iv.TryGetValue<string>(out var t)) r.Add(t); }   // values a planner marked "never in a log"
                    else CollectSecrets(v, r);
                }
                break;
            case JsonArray a: foreach (var i in a) CollectSecrets(i, r); break;
            case JsonValue v when v.TryGetValue<string>(out var text): CollectUriUserInfo(text, r); break;
        }
    }

    /// `scheme://user:pass@host`: the userinfo of a URI inside a config (Hysteria2 carries its auth there).
    static void CollectUriUserInfo(string text, SecretRedactor r)
    {
        int s = text.IndexOf("://", StringComparison.Ordinal); if (s < 0) return; int a = text.IndexOf('@', s + 3); int slash = text.IndexOfAny(new[] { '/', '?', '#' }, s + 3);
        if (a < 0 || (slash >= 0 && slash < a)) return;
        var info = text[(s + 3)..a]; r.Add(info); r.Add(Uri.UnescapeDataString(info)); foreach (var part in info.Split(':')) { r.Add(part); r.Add(Uri.UnescapeDataString(part)); }
    }

    string Write(string name, JsonNode config)
    {
        Directory.CreateDirectory(runtimeDirectory); var path = Path.Combine(runtimeDirectory, name);
        File.WriteAllText(path, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new System.Text.UTF8Encoding(false)); return path;
    }

    /// The core's own copy for one slot: its path is the identity of the slot's process in the routing rules (`process_path -> direct`) and in the per-program traffic, and nothing that works by the main helper's path touches it.
    string PrepareHelperExe(string source, string coreName, string slotId)
    {
        if (string.IsNullOrEmpty(SlotHelperDirectory)) return source;
        var target = Path.GetFullPath(Path.Combine(SlotHelperDirectory, $"{coreName}-slot-{slotId}.exe")); Directory.CreateDirectory(SlotHelperDirectory);
        var from = new FileInfo(source); var to = new FileInfo(target);
        if (!to.Exists || to.Length != from.Length || to.LastWriteTimeUtc != from.LastWriteTimeUtc) { File.Copy(source, target, overwrite: true); File.SetLastWriteTimeUtc(target, from.LastWriteTimeUtc); }
        return target;
    }

    /// The native core of a service slot behind its loopback relay (Hysteria2, Xray or NaiveProxy). A helper is NOT watched like the main cores: a slot never fails the main connection. It lives in the session's job object and ends with it.
    /// `secrets`: values of the server's key that must never reach a log (the Naive key's secret and client id), on top of the credentials found inside the config.
    public async Task<ManagedProcess> StartSlotHelperAsync(Kvn.Domain.ProtocolCore core, string slotId, JsonObject config, int relayPort, CancellationToken ct, IEnumerable<string>? secrets = null)
    {
        if (State != SessionState.Connected || _job is null) throw new InvalidOperationException("Сессия не запущена");
        var coreName = core switch { Kvn.Domain.ProtocolCore.Hysteria => "hysteria", Kvn.Domain.ProtocolCore.Naive => "naive", _ => "xray" };   // the same words as SlotRuntime.HelperCoreName (Cores does not reference Slots)
        CollectSecrets(config, _redactor); if (secrets is not null) foreach (var s in secrets) if (!string.IsNullOrEmpty(s)) _redactor.Add(s);
        var exe = PrepareHelperExe(core switch { Kvn.Domain.ProtocolCore.Hysteria => bundle.Hysteria, Kvn.Domain.ProtocolCore.Naive => bundle.Naive, _ => bundle.Xray }, coreName, slotId);
        var cfg = Write($"{coreName}-slot-{slotId}.json", core switch { Kvn.Domain.ProtocolCore.Hysteria => Kvn.Runtime.HysteriaConfig.Patient((await PinHysteriaServerAsync(config, ct)).Config), Kvn.Domain.ProtocolCore.Naive => await PinNaiveSlotServerAsync(config, ct), _ => Kvn.Runtime.XrayPatience.Apply(config) });
        var args = core switch { Kvn.Domain.ProtocolCore.Hysteria => new[] { "--config", cfg, "--disable-update-check", "--log-level", "info", "client" }, Kvn.Domain.ProtocolCore.Naive => new[] { cfg }, _ => new[] { "run", "-c", cfg } };
        var process = ManagedProcess.Start($"{coreName}-slot-{slotId}", exe, args, Path.GetDirectoryName(exe)!, _job, _redactor);
        process.Line += CoreLine; lock (_helpers) _helpers.Add(process);
        try { await Readiness.WaitTcpAsync("127.0.0.1", relayPort, process.Exited, TimeSpan.FromSeconds(15), coreName, ct); }
        catch { await StopSlotHelperAsync(process); throw; }
        finally { if (core == Kvn.Domain.ProtocolCore.Naive) { try { File.Delete(cfg); } catch (IOException) { } } }   // naive reads its config at launch; the file holds the key's secret, so it does not stay on the disk
        return process;
    }

    /// The Naive server of a slot is dialled at an IPv4 address from the trusted DNS (`host-resolver-rules`, Chromium's `MAP name ip` keeps the SNI and the certificate check): the exits of Naive keys have been seen to answer
    /// an IPv6 CONNECT with 200 and then close it, and a slot cannot restart to IPv4 the way the main connection does. Nothing trusted (or no IPv4 address) leaves the name to naive itself.
    async Task<JsonObject> PinNaiveSlotServerAsync(JsonObject config, CancellationToken ct)
    {
        var clean = (JsonObject)config.DeepClone(); clean.TryAdd("log", "");   // an empty path = the console: the manager reads errors from the pipe
        if (dns is null || !Uri.TryCreate(clean["proxy"]?.ToString(), UriKind.Absolute, out var uri) || uri.HostNameType != UriHostNameType.Dns) return clean;
        try
        {
            var resolved = await dns.ResolveAsync(uri.Host, ct: ct); if (resolved.Source == "system") return clean;
            var v4 = ServerFamily.OrderAddresses(uri.Host, resolved.Addresses.Where(a => !a.Contains(':')).ToList(), false, ServerFamily.Memory).FirstOrDefault(); if (v4 is null) return clean;
            clean["host-resolver-rules"] = $"MAP {uri.Host} {v4}";
            Emit("log", $"[naive][stage=resolve] адрес сервера сервиса из доверенного DNS ({resolved.Source}), IPv4");
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException) { }
        return clean;
    }

    public async Task StopSlotHelperAsync(ManagedProcess process) { lock (_helpers) _helpers.Remove(process); await process.DisposeAsync(); }

    /// A core that failed to start leaves the session's list (the watcher must not take it for a core that died later).
    async Task Discard(ManagedProcess process) { lock (_cores) _cores.Remove(process); await process.DisposeAsync(); }

    ManagedProcess Launch(string name, string exe, params string[] args) => Launch(name, exe, false, args);

    ManagedProcess Launch(string name, string exe, bool redirectStdin, params string[] args)
    {
        var p = ManagedProcess.Start(name, exe, args, Path.GetDirectoryName(exe)!, _job!, _redactor, redirectStdin);
        p.Line += CoreLine; lock (_cores) _cores.Add(p); Emit("start", $"{name} запущен"); return p;
    }

    public async Task StartAsync(JsonObject plan, CancellationToken ct = default)
    {
        if (State is not (SessionState.Idle or SessionState.Failed)) throw new InvalidOperationException("Сессия уже запущена");
        State = SessionState.Starting; _plan = plan; ServerDialsPaused = false; _job = new JobObject(); _cores.Clear(); CollectSecrets(plan, _redactor);
        try
        {
            var outcome = plan["outcome"]?.ToString();
            if (outcome is not ("hybrid_xray_sidecar" or "hysteria_sidecar" or "amnezia_sidecar" or "naive_sidecar" or "native_singbox"))
                throw new SessionException("NotSupported", $"План «{outcome}» ещё не поддержан запуском", Array.Empty<string>());
            await KeepHelperServerOutOfTunAsync(plan, outcome, ct);   // before the config is written: the TUN must never catch the helper's own connection (HelperOutsideTun)
            _naiveRelayDirect = plan["singbox_config"] is not JsonObject front0 || Kvn.Runtime.HelperOutsideTun.RuleOutbound(front0, bundle.Naive) is null or "direct";
            _packetPort = 0; _packets = null; _packetRelay = null; _packetRoute = null; _movedServer = false; _wireGuardCard = null;
            if (outcome == "naive_sidecar" && Kvn.Runtime.NaivePackets.Apply(plan, NaiveTakesPackets, NaiveTakesPackets ? NaiveRelay.FreePort() : 0) && NaiveTakesPackets) _packetPort = plan["singbox_config"]!["outbounds"]!.AsArray().OfType<JsonObject>().Last(o => o["udp_server_port"] is not null)["udp_server_port"]!.GetValue<int>();
            _naivePorts = null; if (outcome == "naive_sidecar" && NaiveRelay.FreePort() is var besidePort && Kvn.Runtime.NaiveTwin.Apply(plan, besidePort)) { _naivePorts = new[] { plan["naive_sidecar"]!["relay_port"]!.GetValue<int>(), besidePort }; _naiveAt = 0; }
            var front = Write("sing-box.json", Kvn.Runtime.UdpPatience.Apply(Kvn.Runtime.TorrentRefusal.Apply(Kvn.Runtime.ServerGate.Mark((JsonObject)plan["singbox_config"]!))));
            // The servers of the pool that sing-box owns are a provider file next to the config (deleted with the runtime folder: it holds the servers' keys).
            if (plan["provider_payload"] is JsonObject providerPayload) WriteProviderFile(plan["singbox_config"]!, providerPayload);
            SocksPort = plan["socks_port"]!.GetValue<int>(); HttpPort = plan["http_port"]!.GetValue<int>(); InternalSocksPort = plan["internal_socks_port"]?.GetValue<int>() ?? SocksPort; InternalHttpPort = plan["internal_http_port"]?.GetValue<int>() ?? HttpPort; int clash = plan["clash_api_port"]?.GetValue<int>() ?? 0; ClashApiPort = clash;
            TunInterface = plan["singbox_config"]!["inbounds"] is JsonArray ins ? ins.OfType<JsonObject>().FirstOrDefault(i => i["type"]?.ToString()?.ToLowerInvariant() == "tun")?["interface_name"]?.ToString() : null;
            // The front does not need the relay to be listening (its outbound connects lazily), so both come up at the same time: the start takes
            // the slower of the two instead of their sum. The first failure cancels the other.
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var sidecarTask = StartSidecarAsync(plan, outcome, both.Token);
            var frontTask = StartFrontAsync(front, clash, both.Token);
            try { await Task.WhenAll(sidecarTask, frontTask); }
            catch { both.Cancel(); try { await Task.WhenAll(sidecarTask, frontTask); } catch { } throw (sidecarTask.IsFaulted ? sidecarTask : frontTask.IsFaulted ? frontTask : sidecarTask.IsCanceled ? sidecarTask : frontTask).Exception?.InnerException ?? new OperationCanceledException(ct); }
            // The front starts on an inert target; the selected member of the provider is pinned through the Clash API before the connection is declared up.
            if (outcome == "native_singbox" && plan["selected_outbound_tag"]?.ToString() is { Length: > 0 } selected && clash > 0) await SelectOutboundAsync(clash, "proxy", selected, ct);
            if (outcome == "hybrid_xray_sidecar") await PinXrayPoolAsync(plan, ct);
            // The core remembers the choice of a selector on the disk: after a session that had moved to the second place (`OpenBesideAsync`) every request of the next one went to that place, where nobody listens (found 2026-12-29).
            if (_naivePorts is not null) await SelectOutboundAsync(clash, "proxy", Kvn.Runtime.NaiveTwin.Tags[0], ct);
            await WatchEntryAsync(plan, outcome!, ct);
            State = SessionState.Connected; Emit("connected", "соединение поднято");
            _watchCts = new CancellationTokenSource(); var watchToken = _watchCts.Token; _ = Task.Run(() => WatchAsync(watchToken));   // detached from the caller's context (see ConnectionService)
        }
        catch (OperationCanceledException) { await TearDownAsync(); State = SessionState.Idle; throw; }
        catch (Exception e)
        {
            var tail = Tail(); await TearDownAsync(); State = SessionState.Failed;
            if (e is SessionException) throw;
            if (LocalPortFailure.Detect(tail.Append(e.Message)) is { } busyPort) { var failure = new SessionException(LocalPortFailure.Kind, LocalPortFailure.Message(busyPort), tail, e); failure.Data["port"] = busyPort; throw failure; }   // a local port could not be bound: not the server's failure
            if (e is CoreExitedException && Kvn.Domain.MissingCoreModule.Detect(tail) is { } missing) throw new SessionException("CoreExited", missing, tail, e);   // the person's own config names a module the core is built without
            throw new SessionException(e is CoreExitedException ? "CoreExited" : e is ReadinessTimeoutException ? "NotReady" : "StartFailed", e.Message, tail, e);
        }
    }

    void WriteProviderFile(JsonNode config, JsonObject payload)
    {
        var provider = (config["providers"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(p => p["tag"]?.ToString() == "__app_nodes");
        if (provider?["path"]?.ToString() is not { Length: > 0 } path) throw new SessionException("StartFailed", "в плане есть серверы пула, но нет файла провайдера", Array.Empty<string>());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, payload.ToJsonString(), new System.Text.UTF8Encoding(false));
    }

    /// Fixes the Xray balancer on the selected server right after the start (the pool's balancer is random until then). A pool of one needs nothing. When the control port does not answer the core is restarted with
    /// the selected server alone: a random server of a hundred is not acceptable, and a start with one server works without the port.
    async Task PinXrayPoolAsync(JsonObject plan, CancellationToken ct)
    {
        var sc = plan["xray_sidecar"]!.AsObject(); var config = (JsonObject)sc["config"]!; var selected = plan["selected_outbound_tag"]?.ToString() ?? "";
        if (selected.Length == 0 || XrayControl.PoolSize(config) < 2) return;
        var (ok, output) = await XrayControl.OverrideAsync(bundle.Xray, sc["api_port"]!.GetValue<int>(), XrayControl.BalancerTag, selected, ct);
        if (ok) return;
        Emit("warn", $"[core-switch] xray: управляющий порт не ответил ({output}); ядро перезапускается с одним выбранным сервером, смена сервера теперь идёт перезапуском");
        var reduced = XrayControl.SingleNodeConfig(config, selected) ?? throw new SessionException("StartFailed", "в пуле Xray нет выбранного сервера", Tail());
        if (_xray is not null) await Discard(_xray);
        var sidecar = Launch("xray", bundle.Xray, "run", "-c", Write("xray.json", Kvn.Runtime.XrayPatience.Apply(reduced))); _xray = sidecar; sc["config"] = reduced; SingleNodeXray = true;
        await Readiness.WaitTcpAsync("127.0.0.1", sc["relay_port"]!.GetValue<int>(), sidecar.Exited, TimeSpan.FromSeconds(15), "Xray", ct);
    }

    /// The hot switch of the Xray pool (port of the hybrid branch of `_hot_switch_selected_node_steps`): the balancer of the running core is pinned to the other server, then sing-box moves its `proxy` selector to the
    /// other loopback relay (`interrupt_exist_connections` cuts what flows through the old one, so every connection is rebuilt through the new server). Nothing is restarted. False means the caller must reconnect;
    /// a refused cut-over puts the previous server back first.
    public async Task<bool> SwitchXrayPoolAsync(JsonObject plan, string outboundTag, string previousTag, CancellationToken ct = default, bool keepOpen = false)
    {
        if (State != SessionState.Connected || SingleNodeXray || plan["xray_sidecar"] is not JsonObject sc) return false;
        int api = sc["api_port"]?.GetValue<int>() ?? 0, clash = plan["clash_api_port"]?.GetValue<int>() ?? 0; if (api <= 0 || clash <= 0) return false;
        var relays = (plan["hybrid_relay_selector_tags"] as JsonArray)?.Select(x => x!.ToString()).ToList() ?? new(); var now = plan["hybrid_relay_selected_tag"]?.ToString() ?? "";
        if (relays.Count < 2) { Emit("warn", "[core-switch] fallback: the relay generations are unavailable"); return false; }
        var (ok, output) = await XrayControl.OverrideAsync(bundle.Xray, api, XrayControl.BalancerTag, outboundTag, ct);
        if (!ok) { Emit("warn", $"[core-switch] xray control plane rejected {outboundTag}: {output}"); return false; }
        ServerDialsPaused = false;   // the choice below ends the hold of the server left
        var next = relays.First(r => r != now);
        try { await SelectOutboundAsync(clash, "proxy", next, ct, 4.0, keepOpen); }
        catch (SessionException e)
        {
            Emit("warn", $"[core-switch] hybrid cut-over rejected ({e.Message}); restoring the previous Xray outbound");
            if (previousTag.Length > 0 && previousTag != outboundTag) await XrayControl.OverrideAsync(bundle.Xray, api, XrayControl.BalancerTag, previousTag, ct);
            return false;
        }
        plan["hybrid_relay_selected_tag"] = next; plan["selected_outbound_tag"] = outboundTag; return true;
    }

    /// Port of `selector_api.select_outbound_when_ready`: PUT /proxies/<selector> {"name": tag}; a refused connection or a timeout means the control plane is not ready yet and is retried until the window ends;
    /// `keepOpen`: the open connections live on where they began, only new ones go to the chosen server (core patch selector-keep).
    /// an HTTP answer is authoritative and is never retried (the core is ready and refused the target: a restart cannot repair an invalid member).
    public static async Task SelectOutboundAsync(int clashApiPort, string selector, string tag, CancellationToken ct, double windowSeconds = 12.0, bool keepOpen = false)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(1) }; var deadline = DateTime.UtcNow.AddSeconds(windowSeconds); string last = "";
        while (true)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Put, $"http://127.0.0.1:{clashApiPort}/proxies/{Uri.EscapeDataString(selector)}{(keepOpen ? "?keep=1" : "")}") { Content = new StringContent(new JsonObject { ["name"] = tag }.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
                using var reply = await http.SendAsync(request, ct); if ((int)reply.StatusCode is >= 200 and < 300) return;
                throw new SessionException("StartFailed", $"sing-box не принял выбранный сервер пула: HTTP {(int)reply.StatusCode}", Array.Empty<string>());
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { last = e.Message; }
            if (DateTime.UtcNow >= deadline) throw new SessionException("NotReady", "sing-box не отвечает на выбор сервера пула: " + last, Array.Empty<string>());
            await Task.Delay(250, ct);
        }
    }

    /// PATCH /configs {"mode"}: the rules that stand behind another mode begin to act, no connection is closed (`Ipv6Refusal.Prepare`).
    public static async Task SetModeAsync(int clashApiPort, string mode, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(4) };
            using var reply = await http.PatchAsync($"http://127.0.0.1:{clashApiPort}/configs", new StringContent(new JsonObject { ["mode"] = mode }.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), ct);
            if (!reply.IsSuccessStatusCode) throw new SessionException("StartFailed", $"sing-box не сменил режим: HTTP {(int)reply.StatusCode}", Array.Empty<string>());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { throw new SessionException("NotReady", "sing-box не отвечает на смену режима: " + e.Message, Array.Empty<string>()); }
    }

    /// The native core that owns the protocol, up and ready (its loopback relay accepts connections).
    async Task StartSidecarAsync(JsonObject plan, string outcome, CancellationToken ct)
    {
        ManagedProcess sidecar;
        switch (outcome)
        {
            case "hybrid_xray_sidecar":
            {
                // The pool holds every Xray server of the library: the core stops parsing at the first outbound it cannot build and names its tag. That server is taken out and the start is repeated
                // (up to three times), then the selected server starts alone (`XrayControl.AfterRefusal`); what was refused is reported in `PrunedOutboundTags` so the caller keeps it out of the next pool.
                var sc = plan["xray_sidecar"]!.AsObject(); var config = (JsonObject)sc["config"]!;
                for (int attempt = 0; ; attempt++)
                {
                    sidecar = Launch("xray", bundle.Xray, "run", "-c", Write("xray.json", Kvn.Runtime.XrayPatience.Apply(config))); _xray = sidecar;
                    try { await Readiness.WaitTcpAsync("127.0.0.1", sc["relay_port"]!.GetValue<int>(), sidecar.Exited, TimeSpan.FromSeconds(15), "Xray", ct); break; }
                    catch (Exception e) when (e is CoreExitedException or ReadinessTimeoutException)
                    {
                        await Task.Delay(100, ct);   // the last lines of the core may still be on their way from the pipe
                        var lines = sidecar.Log.Tail(80); var tag = XrayControl.FailedOutboundTag(lines);
                        // The SELECTED server is never pruned: an Xray without it routes the balancer's empty pick to its first remaining outbound, the protect path, which leaves
                        // DIRECTLY, and the session reported Connected with the user's traffic outside the tunnel (win10 2026-12-06, a real key the core cannot build).
                        if (tag.Length > 0 && tag == (plan["selected_outbound_tag"]?.ToString() ?? ""))
                            throw new SessionException("ConfigRefused", $"Xray не принял выбранный сервер: {XrayControl.RefusalReason(lines)}", lines.ToList(), e);
                        if (e is not CoreExitedException || SingleNodeXray || XrayControl.AfterRefusal(config, tag, plan["selected_outbound_tag"]?.ToString() ?? "", attempt) is not { } next) throw;
                        if (tag.Length > 0) _pruned.Add(tag); await Discard(sidecar); config = next.Config; sc["config"] = config; SingleNodeXray = next.Alone;
                        Emit("warn", next.Alone ? $"[xray] ядро не приняло другие серверы списка: запускаем только с выбранным (попытка {attempt + 2}), смена сервера идёт перезапуском" : $"[xray] ядро не приняло outbound {tag}: запускаем без него (попытка {attempt + 2})");
                    }
                }
                break;
            }
            case "hysteria_sidecar": await StartHysteriaAsync(plan["hysteria_sidecar"]!.AsObject(), ct); break;
            case "naive_sidecar": await StartNaiveAsync(plan["naive_sidecar"]!.AsObject(), ct); break;
            case "native_singbox": break;   // sing-box owns the protocol itself: there is no sidecar to start
            default: await StartAmneziaAsync(plan["amnezia_sidecar"]!.AsObject(), ct); break;
        }
    }

    /// The official Hysteria client resolves the server name with the system DNS, which on a network that forges answers gives "no such host" or a foreign address.
    /// The trusted address goes into the client's server URI, the name stays in the SNI so the certificate is still checked against it.
    /// `ipv6First` puts the IPv6 address first (the caller then watches the window and restarts over IPv4); `retryAddress` is the address of the second attempt.
    async Task<(JsonNode Config, AddressPin? Pin)> PinHysteriaServerAsync(JsonObject config, CancellationToken ct, bool ipv6First = false, string? retryAddress = null)
    {
        if (dns is null || config["server"]?.ToString() is not { Length: > 0 } server) return (config, null);
        var host = Kvn.Import.UrlSplit.Parse(server).Hostname; if (string.IsNullOrEmpty(host) || System.Net.IPAddress.TryParse(host, out _)) return (config, null);
        try
        {
            var resolved = await dns.ResolveAsync(host, ct: ct); if (resolved.Source == "system" || resolved.Addresses.Count == 0) return (config, null);
            var ordered = ServerFamily.OrderAddresses(host, OfStrictFamily(host, resolved.Addresses), ipv6First || StrictFamily == 6, ServerFamily.Memory).ToList();
            var address = retryAddress is not null && ordered.Contains(retryAddress) ? retryAddress : ordered.First();
            var pinned = (JsonObject)config.DeepClone(); var tls = pinned["tls"] as JsonObject ?? new JsonObject(); pinned["tls"] = tls; tls.TryAdd("sni", host);
            pinned["server"] = ServerFamily.ReplaceServerHost(server, address);
            Emit("log", $"[hysteria][stage=resolve] адрес сервера из доверенного DNS ({resolved.Source}), {(address.Contains(':') ? "IPv6" : "IPv4")}");
            return (pinned, new AddressPin(host.ToLowerInvariant(), address, ordered, resolved.Source));
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException) { return (config, null); }
    }

    /// How long the first request through the Hysteria2 relay gets (the QUIC handshake happens on it: the client is lazy).
    public static readonly TimeSpan DefaultHysteriaReadyWait = TimeSpan.FromSeconds(15);
    /// The wait of THIS connect (tests shorten it).
    public TimeSpan HysteriaReadyWait { get; set; } = DefaultHysteriaReadyWait;

    /// The official Hysteria client as a loopback SOCKS5 helper. Its listener opens at once and the server is only contacted on the first request, so
    /// ready = one HTTPS request through the relay reached the internet (proves the server, the password and the path, like the Python manager's functional
    /// readiness). With «IPv6 first» the trusted IPv6 address is pinned first and a server silent over it for `Ipv6FamilyWindow` is tried over IPv4.
    async Task StartHysteriaAsync(JsonObject sc, CancellationToken ct)
    {
        int relayPort = sc["relay_port"]!.GetValue<int>(); string user = sc["relay_username"]!.ToString(), pass = sc["relay_password"]!.ToString();
        string? retryAddress = null; (string Host, string Address)? failedFamily = null; PinnedFamily = null;
        while (true)
        {
            var (config, pin) = await PinHysteriaServerAsync(sc["config"]!.AsObject(), ct, Ipv6First, retryAddress);
            var cfg = Write("hysteria.json", Kvn.Runtime.HysteriaConfig.Patient(config));
            var proc = Launch("hysteria", bundle.Hysteria, "--config", cfg, "--disable-update-check", "--log-level", "info", "client");
            await Readiness.WaitTcpAsync("127.0.0.1", relayPort, proc.Exited, TimeSpan.FromSeconds(15), "Hysteria", ct);
            string? fallback = pin is { IsV6: true, Fallback: { } other } && retryAddress is null && StrictFamily is null ? other : null;
            var outcome = await FirstAnswerAsync("hysteria", relayPort, user, pass, HysteriaReadyWait, proc, fallback is null ? null : Ipv6FamilyWindow, ct); var errors = outcome.Errors; bool retry = outcome.End == StartProbes.End.OtherFamily;
            if (outcome.End == StartProbes.End.CoreExited) throw new CoreExitedException("Hysteria", proc.Exited.Result);
            if (outcome.End == StartProbes.End.Answered)
            {
                // The family that carried the first request is remembered; an IPv6 that failed only now, once IPv4 proved the server (and the password) fine.
                if (pin is not null) { if (StrictFamily is null && Ipv6First) { if (failedFamily is { } f) ServerFamily.Memory.Failed(f.Host, f.Address); ServerFamily.Memory.Succeeded(pin.Host, pin.IsV6 ? 6 : 4); }   /* only a result of an IPv6-first attempt is worth remembering: with the switch off IPv4 was not a finding, and it must not make a later switch-on try IPv4 first */ PinnedFamily = pin.IsV6 ? 6 : 4; }
                Emit("log", $"[hysteria][stage=functional_ready] первый запрос через сервер прошёл за {outcome.Ms} мс" + (outcome.Number > 1 ? $" ({outcome.Host}, запрос {outcome.Number})" : ""));
                return;
            }
            if (!retry) throw new SessionException("TunnelNotReady", (StrictFamily is { } sfam ? $"Только IPv{sfam}: данные не пришли за {HysteriaReadyWait.TotalSeconds:0} с. " : "") + "Ни один запрос не прошёл через сервер Hysteria: " + string.Join("; ", errors.Select(e => $"{e.Key}: {e.Value}")), proc.Log.Tail(8).ToArray());
            failedFamily = (pin!.Host, pin.Address); retryAddress = fallback;
            Emit("log", $"[hysteria][stage=address_family] сервер не ответил по IPv6 за {Ipv6FamilyWindow.TotalSeconds:g} с, повторяю по IPv4");
            await Discard(proc);
        }
    }

    /// A line whose server TOOK the first stream is alive even when the site behind it is slow to answer (vpnbot/owner 2026-12-05 «everything should open»: on some networks the first requests through a fresh tunnel timed out while later ones
    /// answered, and the 5 s window of the fast failover declared such lines dead one after another). Such a line gets the full wait of a slow start, and each request after the server took it gets `AcceptedProbeWait`. A line whose server never
    /// answers keeps the short window. Off = the start check as before 0.9.22.
    public static bool AcceptedRescue { get; set; } = true;
    public static readonly TimeSpan AcceptedProbeWait = TimeSpan.FromSeconds(8), AcceptedLineWait = TimeSpan.FromSeconds(25);
    /// The server of this start has taken a stream: it is slow and not silent, so a spare line never takes its place (`StartRace`). Known the moment it happens, not when the request ends.
    public bool Accepted => EntryAnswerMs is not null;
    /// From the first request to the server: when it took a stream, and when the first site answered through it (null = never, or the core of this line does not say). For the reports.
    public long? EntryAnswerMs { get; private set; }
    public long? FirstDataMs { get; private set; }

    // ---- the first byte from the entry of a line that dials through the front ----
    // Xray and sing-box itself say nothing about their servers; their connections pass the server gate of the front, and it remembers when the server spoke (core patch entry-answer, the same code as Android 0077).
    // Not measured: a line behind the WARP entry (its connections go into the tunnel of WARP) and XHTTP over QUIC.
    string? _entry, _entryHello; System.Diagnostics.Stopwatch? _entryClock;
    string? EntryOf(JsonObject plan, string outcome)
    {
        _entryHello = null;
        var tag = plan["selected_outbound_tag"]?.ToString() ?? ""; if (tag.Length == 0) return null;
        static JsonObject? Tagged(JsonNode? list, string tag) => (list as JsonArray)?.OfType<JsonObject>().FirstOrDefault(o => o["tag"]?.ToString() == tag);
        (string Host, int Port)? target = null;
        if (outcome == "hybrid_xray_sidecar" && plan["warp_entry"] is null && Tagged(plan["xray_sidecar"]?["config"]?["outbounds"], tag) is { } xray && Kvn.Runtime.XrayOutbound.TcpTarget(xray) is { } t) { target = (t.Host, t.Port); if (t.TlsName is not null) _entryHello = Kvn.Runtime.XrayOutbound.FingerprintOf(xray); }
        else if (outcome == "native_singbox" && (Tagged(plan["singbox_config"]?["outbounds"], tag) ?? Tagged(plan["provider_payload"]?["outbounds"], tag)) is { } own && own["server"]?.ToString() is { Length: > 0 } host && int.TryParse(own["server_port"]?.ToString(), out var port)) target = (host.Trim('[', ']'), port);
        return target is not { } found ? null : $"{(found.Host.Contains(':') ? $"[{found.Host}]" : found.Host)}:{found.Port}";
    }

    static HttpClient EntryClient() => new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(1) };
    string EntryAddress => $"http://127.0.0.1:{ClashApiPort}/entry?server={Uri.EscapeDataString(_entry!)}";

    async Task WatchEntryAsync(JsonObject plan, string outcome, CancellationToken ct)
    {
        _entry = ClashApiPort > 0 ? EntryOf(plan, outcome) : null; if (_entry is null) return;
        try { using var http = EntryClient(); using var reply = await http.PutAsync(EntryAddress, null, ct); if (!reply.IsSuccessStatusCode) _entry = null; else _entryClock = System.Diagnostics.Stopwatch.StartNew(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { _entry = null; }   // a number for a report never stops a connect
    }

    /// When the entry of this line sent its first byte, from the end of the start (null: nothing came), and how long ago that start was. Null: not measured for this line.
    public async Task<EntryHeard?> AskEntryAsync()
    {
        if (_entry is null || _entryClock is not { } clock || State != SessionState.Connected) return null; long since = clock.ElapsedMilliseconds;
        try
        {
            using var http = EntryClient(); var said = JsonNode.Parse(await http.GetStringAsync(EntryAddress)); long ms = said?["ms"]?.GetValue<long>() ?? -1; var steps = said?["steps"]?.ToString() ?? "";
            if (ms >= 0) EntryAnswerMs ??= ms; Emit("log", $"[entry] первый байт от входа: {(ms >= 0 ? $"{ms} мс" : "не пришёл")}, прошло {since} мс{(steps.Length > 0 ? ", шаги " + steps : "")}"); return new(ms >= 0 ? ms : null, since, steps, _entryHello);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return null; }
    }
    /// Called when the first request goes to the server: names, files and processes are ready, so the time of the SERVER counts from here (a slow PC needs seconds before it).
    public Action? ServerAsked { get; set; }
    TimeSpan Rescue(TimeSpan deadline, string core, long acceptedMs)
    {
        if (!AcceptedRescue || AcceptedLineWait <= deadline) return deadline;
        Emit("log", $"[{core}][stage=accepted] сервер принял соединение за {acceptedMs} мс, сайт пока не ответил: линия жива, жду ответа до {AcceptedLineWait.TotalSeconds:0} с вместо {deadline.TotalSeconds:0} с");
        return AcceptedLineWait;
    }

    /// The start check of a helper core: real HTTPS requests through its loopback relay, overlapping (StartProbes). Every request that did not answer is a line in the journal: the wait of 2026-12-23 had none and looked like a hang.
    async Task<StartProbes.Outcome> FirstAnswerAsync(string core, int relayPort, string user, string pass, TimeSpan wait, ManagedProcess proc, TimeSpan? familyWindow, CancellationToken ct)
    {
        ServerAsked?.Invoke(); var asked = System.Diagnostics.Stopwatch.StartNew();
        var outcome = await StartProbes.RunAsync(HttpsEndpoints, (host, path, stop) => Socks5Probe.HttpsStagedAsync(relayPort, user, pass, host, path, TimeSpan.FromSeconds(4), AcceptedRescue ? AcceptedProbeWait : null, stop, () => EntryAnswerMs ??= asked.ElapsedMilliseconds), wait, proc.Exited,
            accepted: (deadline, ms) => Rescue(deadline, core, ms), familyWindow: familyWindow, failed: line => Emit("log", $"[{core}][stage=probe] {line}"), ct: ct);
        if (outcome.End == StartProbes.End.Answered) FirstDataMs = asked.ElapsedMilliseconds; return outcome;
    }

    /// How long a NaiveProxy key gets to carry its first HTTPS request (a node needs a moment after a key is issued; 25 s, not more: a wrong or
    /// expired key must not hold a connect for over a minute with no word).
    public static readonly TimeSpan DefaultNaiveReadyWait = TimeSpan.FromSeconds(25);
    /// The wait of THIS connect (tests shorten it). Until 1.0.34 the supervisor cut it to 5 s whenever another line existed; now a spare line is asked beside it (`StartRace`).
    public TimeSpan NaiveReadyWait { get; set; } = DefaultNaiveReadyWait;
    static readonly (string Host, string Path)[] HttpsEndpoints = { ("www.google.com", "/generate_204"), ("connectivitycheck.gstatic.com", "/generate_204"), ("cp.cloudflare.com", "/generate_204") };

    /// The stock naive client as a loopback SOCKS5 helper. Its config holds the key's secret, so the file exists only while the process starts
    /// (naive reads it at launch) and is deleted as soon as the relay listens or the start fails. Ready = one HTTPS request through naive reached
    /// the internet, which proves the key is accepted and the path works (a bare listener proves neither).
    async Task StartNaiveAsync(JsonObject sc, CancellationToken ct)
    {
        var baseConfig = (JsonObject)sc["config"]!.DeepClone(); baseConfig.TryAdd("log", "");   // an empty path = the console: the manager reads errors from the pipe
        int relayPort = sc["relay_port"]!.GetValue<int>(); string user = sc["relay_username"]!.ToString(), pass = sc["relay_password"]!.ToString();
        string serverHost = sc["server_host"]?.ToString() ?? ""; AddressPin? pin = null; string? retryAddress = null; (string Host, string Address)? failedFamily = null;
        PinnedFamily = null;
        while (true)
        {
            var config = (JsonObject)baseConfig.DeepClone();
            // The server's address from the trusted DoH goes to naive as `host-resolver-rules` (Chromium's `MAP name ip` keeps the SNI and the certificate check);
            // without a trusted answer, or for an IPv6-only server with «IPv6 first» off, naive resolves the name itself. With «IPv6 first» the IPv6 address goes
            // first (unless the memory says this name answered over IPv4 or not over IPv6) and a silent IPv6 is left for IPv4 after `Ipv6FamilyWindow`.
            pin = await PinNaiveAddressAsync(serverHost, retryAddress, ct);
            RunningRelay? relay = null;
            if (pin is not null)
            {
                config["host-resolver-rules"] = $"MAP {pin.Host} {(pin.IsV6 ? $"[{pin.Address}]" : pin.Address)}";
                Emit("log", $"[naive][stage=resolve] адрес сервера из доверенного DNS ({pin.Source}), {(pin.IsV6 ? "IPv6" : "IPv4")}");
                if (NaiveDialRace && _naiveRelayDirect && NaiveRelay.ServerPort(config) is { } serverPort)
                {
                    relay = StartNaiveRelay(pin.Address, serverPort, ct); _relayNow = relay; _relayRoute = (pin.Host, pin.Address, serverPort, relay.Port); ServerDialsPaused = false;
                    config["host-resolver-rules"] = $"MAP {pin.Host} 127.0.0.1:{relay.Port}";
                }
            }
            var cfg = Write("naive.json", config); _naiveConfig = (config, relayPort); ManagedProcess proc; var packets = Task.CompletedTask;
            try
            {
                proc = Launch("naive", bundle.Naive, cfg); if (_packetPort > 0 && _packets is not { Exited.IsCompleted: false }) packets = StartPacketClientAsync(config, relayPort, ct);
                await Readiness.WaitTcpAsync("127.0.0.1", relayPort, proc.Exited, TimeSpan.FromSeconds(15), "NaiveProxy (SOCKS)", ct);
                if (relay is not null) await relay.Ready;   // both came up side by side
                await packets;
            }
            finally { try { File.Delete(cfg); } catch (IOException) { } }
            string? fallback = pin is { IsV6: true, Fallback: { } other } && retryAddress is null ? other : null;
            var outcome = await FirstAnswerAsync("naive", relayPort, user, pass, NaiveReadyWait, proc, fallback is null ? null : Ipv6FamilyWindow, ct); var errors = outcome.Errors; bool retry = outcome.End == StartProbes.End.OtherFamily;
            if (outcome.End == StartProbes.End.CoreExited) throw new CoreExitedException("NaiveProxy", proc.Exited.Result);
            if (outcome.End == StartProbes.End.Answered)
            {
                // The family that carried the first request is remembered; an IPv6 that failed is remembered only now, once IPv4 proved the server (and the key) fine,
                // so a wrong key never marks IPv6 as dead.
                if (pin is not null) { if (StrictFamily is null && Ipv6First) { if (failedFamily is { } f) ServerFamily.Memory.Failed(f.Host, f.Address); ServerFamily.Memory.Succeeded(pin.Host, pin.IsV6 ? 6 : 4); }   /* only a result of an IPv6-first attempt is worth remembering: with the switch off IPv4 was not a finding, and it must not make a later switch-on try IPv4 first */ PinnedFamily = pin.IsV6 ? 6 : 4; }
                Emit("log", $"[naive][stage=functional_ready] первый запрос через сервер прошёл за {outcome.Ms} мс" + (outcome.Number > 1 ? $" ({outcome.Host}, запрос {outcome.Number})" : ""));
                return;
            }
            if (!retry) throw new SessionException("TunnelNotReady", (StrictFamily is { } sfam ? $"Только IPv{sfam}: данные не пришли за {NaiveReadyWait.TotalSeconds:0} с. " : "") + "Ни один запрос не прошёл через сервер NaiveProxy: " + string.Join("; ", errors.Select(e => $"{e.Key}: {e.Value}")), proc.Log.Tail(8).ToArray());
            failedFamily = (pin!.Host, pin.Address); retryAddress = fallback;
            Emit("log", $"[naive][stage=address_family] сервер не ответил по IPv6 за {Ipv6FamilyWindow.TotalSeconds:g} с, повторяю по IPv4");
            await Discard(proc); if (relay is not null) await Discard(relay.Process); if (_packets is { } wrongFamily) { _packets = null; await StopSlotHelperAsync(wrongFamily); }
        }
    }

    // ---- UDP of a line whose exit takes it apart has a naive client of its own (`NaivePackets`) ----
    // It is started with the main one and, like every naive client, opens its connection to the server at once, so the first packet of a call waits for nothing. The session does not depend on it: without it the core leads the packets to the main client. It goes
    // through the relay the main client had at that moment; when the main one moves to another relay (`OpenBesideAsync`), the old relay stays for the packets, so that a call is not cut.
    int _packetPort; ManagedProcess? _packets; (JsonObject Config, int Port) _naiveConfig; bool _movedServer; RunningRelay? _packetRelay; (string Host, string Address, int ServerPort, int Port)? _packetRoute;

    /// Out of the list whose every end is the end of the session, still a process of the session.
    void Unwatch(ManagedProcess process) { lock (_cores) _cores.Remove(process); lock (_helpers) _helpers.Add(process); }

    async Task StartPacketClientAsync(JsonObject config, int mainPort, CancellationToken ct)
    {
        var own = (JsonObject)config.DeepClone(); Kvn.Runtime.NaiveTwin.Listen(own, mainPort, _packetPort); var cfg = Write("naive-packets.json", own); var client = Launch("naive-packets", bundle.Naive, cfg); Unwatch(client);
        try
        {
            await Readiness.WaitTcpAsync("127.0.0.1", _packetPort, client.Exited, TimeSpan.FromSeconds(15), "NaiveProxy (UDP)", ct); _packets = client;
            Emit("log", "[naive][stage=packets] сервер передаёт UDP: для него отдельное соединение");
            _ = client.Exited.ContinueWith(_ => { if (State == SessionState.Connected && ReferenceEquals(_packets, client)) Emit("warn", "[naive][stage=packets] клиент для UDP завершился, UDP идёт вместе с остальными запросами"); }, TaskScheduler.Default);
        }
        catch (Exception e) when (e is CoreExitedException or ReadinessTimeoutException) { await StopSlotHelperAsync(client); Emit("warn", "[naive][stage=packets] клиент для UDP не поднялся, UDP идёт вместе с остальными запросами: " + e.Message); }
        finally { try { File.Delete(cfg); } catch (IOException) { } }
    }

    /// The numbers of the packets since the last call (core patch udp-packet-numbers), null when this line has none; `probe`: measure the round trip to the exit first, up to 8 s. `Reconnects`: how often the connection under them was replaced.
    public async Task<(string Text, int Reconnects)?> PacketReportAsync(bool probe, CancellationToken ct)
    {
        if (State != SessionState.Connected || _packetPort <= 0 || _naivePorts is null || ClashApiPort <= 0) return null;
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(12) }; using var reply = await http.GetAsync($"http://127.0.0.1:{ClashApiPort}/proxies/{Kvn.Runtime.NaiveTwin.Tags[0]}/packets{(probe ? "?probe=1" : "")}", ct);
            return reply.StatusCode == System.Net.HttpStatusCode.OK ? (await reply.Content.ReadAsStringAsync(ct), Interlocked.Exchange(ref _packetReconnects, 0)) : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }
    int _packetReconnects;

    /// The short breaks of every outbound since the last call (core patch line-pauses): the core counts them while data moves, nothing runs for it. `newNetwork`: a silence that is going on belongs to the change of the network. Null: the core did not answer.
    public async Task<string?> LinePausesAsync(bool newNetwork, CancellationToken ct)
    {
        if (State != SessionState.Connected || ClashApiPort <= 0) return null;
        try { using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) }; using var reply = await http.GetAsync($"http://127.0.0.1:{ClashApiPort}/connections/pauses{(newNetwork ? "?network=new" : "")}", ct); return reply.IsSuccessStatusCode ? await reply.Content.ReadAsStringAsync(ct) : null; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    async Task StopPacketRelayAsync() { if (_packetRelay is not { } relay) return; _packetRelay = null; await StopSlotHelperAsync(relay.Process); Emit("log", "[naive][stage=packets] путь UDP к серверу закрыт"); }
    async Task StartPacketRelayAsync(CancellationToken ct)
    {
        if (_packets is not null) Interlocked.Increment(ref _packetReconnects);   // both ways are opened anew, the packets' own included
        if (_packetRoute is not { } route) return; var relay = StartNaiveRelay(route.Address, route.ServerPort, ct, route.Port); Unwatch(relay.Process);
        try { await relay.Ready; _packetRelay = relay; } catch (Exception e) when (e is CoreExitedException or ReadinessTimeoutException) { await StopSlotHelperAsync(relay.Process); Emit("warn", "[naive][stage=packets] ретранслятор для UDP не поднялся: " + e.Message); }
    }

    /// The NaiveProxy dial race (see `NaiveRelay`): on by default; off = naive dials the pinned address itself, as before 0.9.57.
    public bool NaiveDialRace { get; init; } = true;
    /// The exit of this NaiveProxy line takes UDP apart (the word of the service about the line); without it every packet is refused at once.
    public bool NaiveTakesPackets { get; init; }
    /// The helper's own connection goes `direct` (not into the WARP entry hop): only then is the relay in its path.
    bool _naiveRelayDirect = true;

    sealed record RunningRelay(ManagedProcess Process, int Port, Task Ready);

    // ---- a server that went silent in a running session is left alone (owner 2026-12-22: «программа должна не спамить») ----
    // Every program goes on asking, and each request became a new connection to the dead server: ~1200 handshakes a minute on the owner's PC, for as long as the line stayed. While the dials are paused nothing reaches the server
    // and the programs get their failure on this PC; only `CheckServerAsync` looks at the server now and then. NaiveProxy: its loopback relay is stopped. Xray (VLESS, VMess, Trojan) and the protocols of
    // sing-box itself: the `proxy` selector is held (core patch `selector-hold.patch`, the same code as Android 0045) and refuses at once. Hysteria and AWG have no such storm: one connection of their own, its retries paced by the core.
    /// A hold runs out by itself, so a program that hangs or dies does not leave the connections shut; every failed check of the server prolongs it (at most a minute apart).
    static readonly TimeSpan HoldWindow = TimeSpan.FromMinutes(3);
    JsonObject? _plan; (string Host, string Address, int ServerPort, int Port)? _relayRoute; RunningRelay? _relayNow; readonly SemaphoreSlim _relayGate = new(1, 1); TaskCompletionSource _coresChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    JsonObject? XrayOutboundNow() => _plan?["xray_sidecar"]?["config"]?["outbounds"] is JsonArray all && _plan["selected_outbound_tag"]?.ToString() is { Length: > 0 } tag ? all.OfType<JsonObject>().FirstOrDefault(o => o["tag"]?.ToString() == tag) : null;
    /// The control port of sing-box when `proxy` is a selector in this plan, else 0 (Naive, Hysteria, AWG: a plain SOCKS outbound to their helper).
    int SelectorHoldPort => _plan?["singbox_config"]?["outbounds"] is JsonArray all && all.OfType<JsonObject>().Any(o => o["tag"]?.ToString() == "proxy" && o["type"]?.ToString() == "selector") ? _plan["clash_api_port"]?.GetValue<int>() ?? 0 : 0;
    /// Whether this session's new connections to the server can be held back.
    public bool CanPauseServerDials => State == SessionState.Connected && (_relayRoute is not null || SelectorHoldPort > 0);
    public bool ServerDialsPaused { get; private set; }
    void CoresChanged() => Interlocked.Exchange(ref _coresChanged, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    /// PUT /proxies/proxy/hold: new connections through the selector are refused for the given time, zero lets them through.
    async Task<bool> HoldSelectorAsync(TimeSpan time, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
            using var reply = await http.PutAsync($"http://127.0.0.1:{SelectorHoldPort}/proxies/proxy/hold", new StringContent(new JsonObject { ["ms"] = (long)time.TotalMilliseconds }.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), ct);
            if (reply.IsSuccessStatusCode) return true; Emit("warn", $"[sing-box][stage=paused] ядро не приняло паузу: HTTP {(int)reply.StatusCode}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { Emit("warn", "[sing-box][stage=paused] ядро не ответило на паузу: " + e.Message); }
        return false;
    }

    /// Called again while paused, it prolongs the hold.
    public async Task<bool> PauseServerDialsAsync()
    {
        await _relayGate.WaitAsync();
        try
        {
            if (!CanPauseServerDials) return false;
            if (_relayRoute is not null)
            {
                if (ServerDialsPaused || _relayNow is not { } relay) return false;
                ServerDialsPaused = true; _relayNow = null; await Task.WhenAll(Discard(relay.Process), StopPacketRelayAsync()); CoresChanged();   // out of the watched list first, then killed: the end of the relay is not the end of the session
            }
            else
            {
                if (!await HoldSelectorAsync(HoldWindow)) return false;
                if (ServerDialsPaused) return true; ServerDialsPaused = true;
            }
            Emit("log", $"[{(_relayRoute is not null ? "naive" : "sing-box")}][stage=paused] сервер молчит: новые подключения к нему остановлены, дальше только редкая проверка"); return true;
        }
        finally { _relayGate.Release(); }
    }

    /// NaiveProxy keeps every request in one connection to the server; when that connection goes dead on a lossy path the whole line looks dead although a new one works (field case 2026-12-27). True = the server answered a handshake of its
    /// own and the relay was started again on the same port: the stuck connections are closed, naive keeps running and opens a new one. A server that does not answer changes nothing.
    public bool CanRenewServerConnection => State == SessionState.Connected && _relayRoute is not null && !ServerDialsPaused;
    public async Task<bool> RenewServerConnectionAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (!CanRenewServerConnection || await CheckServerAsync(timeout, ct) != ServerCheck.Answered) return false;
        await _relayGate.WaitAsync(ct);
        try
        {
            if (!CanRenewServerConnection || _relayRoute is not { } route || _relayNow is not { } stuck) return false;
            ServerDialsPaused = true; _relayNow = null; await Task.WhenAll(Discard(stuck.Process), StopPacketRelayAsync()); CoresChanged();   // the same order as a pause; if the new relay does not come up, the session is left as a paused one, which the supervisor resumes
            var relay = StartNaiveRelay(route.Address, route.ServerPort, ct, route.Port);
            try { await relay.Ready; } catch { await Discard(relay.Process); throw; }
            if (State != SessionState.Connected) { await Discard(relay.Process); return false; }
            _relayNow = relay; await StartPacketRelayAsync(ct); ServerDialsPaused = false; CoresChanged();
            Emit("log", "[naive][stage=renewed] соединение с сервером замолчало, сервер отвечает: застрявшее закрыто, открывается новое"); return true;
        }
        finally { _relayGate.Release(); }
    }

    int[]? _naivePorts; int _naiveAt; (List<ManagedProcess> Cores, string Tag, bool Server)? _draining;
    public bool CanOpenBeside => State == SessionState.Connected && _naivePorts is not null && !ServerDialsPaused;

    /// New requests get no answer while an old download still goes: a second naive client with a connection of its own is started, a request through it proves that it works, and only then the new connections of the programs go to it. The first
    /// client finishes what it carries and goes when nothing has moved for 30 s, after 10 minutes at the latest. False = the server does not take a new connection either; the line is as it was.
    public Task<bool> OpenBesideAsync(CancellationToken ct) => OpenBesideAsync(null, ct);

    (int Card, string? To)? _wireGuardCard;
    /// Part of this session goes out through ONE network card and the way to the server is another one now: the WireGuard helper binds its socket to the card that led to the server at the start, the relay of a NaiveProxy server taken without
    /// a restart under the TUN is told a card by its name.
    public bool BoundToOtherCard => _movedServer && TunInterface is not null || _wireGuardCard is { } own && PhysicalUplink.TryResolve(own.To ?? "8.8.8.8", TunInterface ?? _pastTun)?.InterfaceIndex != own.Card;

    /// Can the new connections go to another NaiveProxy server while the open ones stay (`MoveNaiveAsync`)? What the front was told at the start about packets has to be true for that server too, and its client must be able to leave directly.
    /// Under the TUN too since 1.1.3: the address of the other server is asked past it (`PinNaiveAddressAsync`) and its relay goes out through the card that leads there (`PhysicalUplink.CardPast`).
    public bool CanMoveNaive(bool takesPackets) => CanOpenBeside && _naiveRelayDirect && NaiveDialRace && dns is not null && takesPackets == NaiveTakesPackets;

    /// Another server of NaiveProxy takes the new connections (a planned restart of this one, owner 2026-12-31: a live connection is never cut by us). Its client comes up in the free place and proves itself with a request; the client of the old server lives until
    /// everything it carries has ended or the server ends it, `keepOld` at the longest. A call stays with the old server too: the packets move when no socket is open. False = the other server did not answer, the line is as it was.
    public Task<bool> MoveNaiveAsync(JsonObject sidecar, TimeSpan keepOld, CancellationToken ct) => OpenBesideAsync((sidecar, keepOld), ct);

    async Task<bool> OpenBesideAsync((JsonObject Sidecar, TimeSpan KeepOld)? other, CancellationToken ct)
    {
        await _relayGate.WaitAsync(ct); bool wasMoved = _movedServer;
        try
        {
            if (!CanOpenBeside || _naivePorts is not { } ports || _plan?["naive_sidecar"] is not JsonObject running) return false; var sidecar = other?.Sidecar ?? running;
            if (other is not null) { if (_draining is { Server: true }) return false; /* the place is still taken by a server that was left: its connections are not cut for a second move */ CollectSecrets(sidecar, _redactor); _movedServer = true; }
            await EndDrainAsync();   // its place is needed; whatever it still had has been waiting since the replacement before this one
            int next = 1 - _naiveAt; List<ManagedProcess> before; lock (_cores) before = _cores.ToList(); var (relay, route, packets) = (_relayNow, _relayRoute, _packets);
            var old = before.Where(p => p.Name is "naive" or "naive-relay").ToList(); List<ManagedProcess> Started() { lock (_cores) return _cores.Except(before).ToList(); }
            try
            {
                await StartNaiveAsync(Kvn.Runtime.NaiveTwin.Helper(sidecar, ports[next]), ct);
                if (other is not null && TunInterface is not null && ReferenceEquals(relay, _relayNow)) throw new SessionException("TunnelNotReady", "адрес другого сервера не узнан, мимо TUN к нему не выйти", Array.Empty<string>());
                await SelectOutboundAsync(ClashApiPort, "proxy", Kvn.Runtime.NaiveTwin.Tags[next], ct, 4.0, keepOpen: true);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                _movedServer = wasMoved; (_relayNow, _relayRoute) = (relay, route); foreach (var p in Started()) await Discard(p); CoresChanged();
                if (!ReferenceEquals(packets, _packets) && _packets is { } behindIt) { _packets = null; await StopSlotHelperAsync(behindIt); }   // it came up behind the relay that has just gone
                Emit("log", (other is null ? "[naive][stage=beside] второе соединение с сервером не поднялось: " : "[naive][stage=beside] другой сервер не поднялся рядом: ") + e.Message); return false;
            }
            lock (_cores) foreach (var p in old) _cores.Remove(p);   // out of the watched list: its end is not the end of the session
            if (!ReferenceEquals(packets, _packets)) { _packetRoute = null; await StopPacketRelayAsync(); }   // the client of the packets had ended and came up anew behind the new relay
            else if (packets is not null && _packetRoute is null && relay is not null) { old.Remove(relay.Process); Unwatch(relay.Process); (_packetRelay, _packetRoute) = (relay, route); Emit("log", "[naive][stage=packets] прежний путь к серверу остаётся за UDP"); }
            var left = (old, Kvn.Runtime.NaiveTwin.Tags[_naiveAt], other is not null); _draining = left; _naiveAt = next; if (other is not null) _plan["naive_sidecar"] = sidecar.DeepClone(); CoresChanged();
            if (other is { } moved) { Emit("log", "[naive][stage=beside] новые соединения идут через другой сервер, открытые живут на прежнем"); _ = Task.Run(() => LeaveServerAsync(left, moved.KeepOld)); return true; }
            Emit("log", "[naive][stage=beside] новые запросы оставались без ответа: для них поднято второе соединение с сервером, загрузки в первом идут дальше"); _ = Task.Run(() => DrainAsync(left)); return true;
        }
        finally { _relayGate.Release(); }
    }

    /// The old server is left by its own connections: nothing is closed for being quiet. The packets go to the new server in a moment without an open socket.
    async Task LeaveServerAsync((List<ManagedProcess> Cores, string Tag, bool Server) left, TimeSpan keep)
    {
        var end = DateTime.UtcNow + keep; bool packets = _packets is not null;
        while (State == SessionState.Connected && DateTime.UtcNow < end)
        {
            await Task.Delay(TimeSpan.FromSeconds(5)); if (_draining?.Cores != left.Cores) return;
            if (packets && await OpenPacketsAsync() == 0) { await MovePacketsAsync(); packets = false; }
            if (!packets && (await CarriedByAsync(left.Tag)).Open == 0) break;
        }
        if (State == SessionState.Connected && packets) await MovePacketsAsync();
        await _relayGate.WaitAsync(); try { if (_draining?.Cores == left.Cores) await EndDrainAsync(); } finally { _relayGate.Release(); }
    }

    /// A new client for the packets, behind the relay of the server that is used now, on the port the front knows.
    async Task MovePacketsAsync()
    {
        await _relayGate.WaitAsync();
        try
        {
            if (State != SessionState.Connected || _packetPort <= 0 || ServerDialsPaused) return; if (_packets is { } old) { _packets = null; await StopSlotHelperAsync(old); }
            _packetRoute = null;
            if (_packetRelay is { } road && _draining is { } left) { _packetRelay = null; lock (_helpers) _helpers.Remove(road.Process); left.Cores.Add(road.Process); }   // the client of the old server goes through it too and still has connections
            else await StopPacketRelayAsync();
            await StartPacketClientAsync(_naiveConfig.Config, _naiveConfig.Port, CancellationToken.None); Interlocked.Increment(ref _packetReconnects);
        }
        finally { _relayGate.Release(); }
    }

    async Task DrainAsync((List<ManagedProcess> Cores, string Tag, bool Server) left)
    {
        var end = DateTime.UtcNow.AddMinutes(10); var movedAt = DateTime.UtcNow; long moved = -1;
        while (State == SessionState.Connected && DateTime.UtcNow < end && DateTime.UtcNow - movedAt < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(TimeSpan.FromSeconds(5)); if (_draining?.Cores != left.Cores) return;
            var (open, bytes) = await CarriedByAsync(left.Tag); if (open == 0) break; if (bytes != moved) { moved = bytes; movedAt = DateTime.UtcNow; }
        }
        await _relayGate.WaitAsync(); try { if (_draining?.Cores == left.Cores) await EndDrainAsync(); } finally { _relayGate.Release(); }
    }

    async Task EndDrainAsync() { if (_draining is not { } left) return; _draining = null; foreach (var p in left.Cores) await p.DisposeAsync(); Emit("log", "[naive][stage=beside] первое соединение отработало и закрыто"); }

    /// Open sockets of programs whose packets go through the line; an answer that cannot be read counts as one.
    async Task<int> OpenPacketsAsync()
    {
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) }; using var doc = System.Text.Json.JsonDocument.Parse(await http.GetByteArrayAsync($"http://127.0.0.1:{ClashApiPort}/connections"));
            return !doc.RootElement.TryGetProperty("connections", out var all) || all.ValueKind != System.Text.Json.JsonValueKind.Array ? 0 : all.EnumerateArray().Count(c => c.TryGetProperty("metadata", out var m) && m.TryGetProperty("network", out var n) && n.ToString() == "udp" && c.TryGetProperty("chains", out var chain) && chain.EnumerateArray().Any(x => Kvn.Runtime.NaiveTwin.Tags.Contains(x.ToString())));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return 1; }
    }

    /// The members of the selector that lead to the server in use: after a move the other place still carries what belongs to the server that was left.
    public IReadOnlyList<string> NaiveTags => _draining is { Server: true } ? new[] { Kvn.Runtime.NaiveTwin.Tags[_naiveAt] } : Kvn.Runtime.NaiveTwin.Tags;

    /// The connections that go through one member of the selector and the bytes they have moved (packets with a client of their own do not hold it); an answer that cannot be read counts as «still busy».
    async Task<(int Open, long Bytes)> CarriedByAsync(string tag)
    {
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) }; using var doc = System.Text.Json.JsonDocument.Parse(await http.GetByteArrayAsync($"http://127.0.0.1:{ClashApiPort}/connections"));
            if (!doc.RootElement.TryGetProperty("connections", out var all) || all.ValueKind != System.Text.Json.JsonValueKind.Array) return (0, 0); int open = 0; long bytes = 0;
            foreach (var c in all.EnumerateArray()) if (!(_packets is { Exited.IsCompleted: false } && c.TryGetProperty("metadata", out var m) && m.TryGetProperty("network", out var n) && n.ToString() == "udp") && c.TryGetProperty("chains", out var chain) && chain.EnumerateArray().Any(x => x.ToString() == tag)) { open++; bytes += c.GetProperty("download").GetInt64() + c.GetProperty("upload").GetInt64(); }
            return (open, bytes);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return (1, -2); }
    }

    /// The programs whose requests wait in a dead connection ask again at once when it is closed.
    public async Task CloseConnectionsAsync(IEnumerable<string> ids, CancellationToken ct)
    {
        if (ClashApiPort <= 0) return; using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        foreach (var id in ids) try { using var _ = await http.DeleteAsync($"http://127.0.0.1:{ClashApiPort}/connections/{Uri.EscapeDataString(id)}", ct); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return; }
    }

    public async Task<bool> ResumeServerDialsAsync(CancellationToken ct)
    {
        await _relayGate.WaitAsync(ct);
        try
        {
            if (!ServerDialsPaused || !CanPauseServerDials) return false;
            if (_relayRoute is not { } route)
            {
                if (!await HoldSelectorAsync(TimeSpan.Zero, ct)) return false;
                ServerDialsPaused = false; return true;
            }
            var relay = StartNaiveRelay(route.Address, route.ServerPort, ct, route.Port);   // the same loopback port: naive keeps running and dials it again by itself
            try { await relay.Ready; } catch { await Discard(relay.Process); throw; }
            if (State != SessionState.Connected) { await Discard(relay.Process); return false; }
            _relayNow = relay; await StartPacketRelayAsync(ct); ServerDialsPaused = false; CoresChanged(); return true;
        }
        finally { _relayGate.Release(); }
    }

    /// One TLS handshake with the server under its real name (a plain connect when the line has no TLS), past the cores: the only thing sent to a silent server. The certificate is the core's business; a finished handshake is an answer.
    /// `NotPossible` = nothing to check this way (a UDP line, a core of its own kind).
    public async Task<ServerCheck> CheckServerAsync(TimeSpan timeout, CancellationToken ct)
    {
        string address; int port; string? tlsName; bool pastTun = false;
        if (_relayRoute is { } route) (address, port, tlsName) = (route.Address, route.ServerPort, route.Host);
        else
        {
            if (dns is null || XrayOutboundNow() is not { } outbound || Kvn.Runtime.XrayOutbound.TcpTarget(outbound) is not { } target) return ServerCheck.NotPossible;
            try { address = (await dns.ResolveAsync(target.Host, ct: ct)).Addresses.OrderBy(a => a.Contains(':')).First(); } catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException) { return ServerCheck.NotPossible; }
            (port, tlsName, pastTun) = (target.Port, target.TlsName, TunInterface is not null);   // the servers of Naive and Hysteria are excluded from the TUN, an Xray server is not: the check would go into the tunnel it checks
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout); var stage = ServerCheck.NoConnection; var ip = System.Net.IPAddress.Parse(address);
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient(ip.AddressFamily); if (pastTun && !PhysicalUplink.Bind(tcp.Client, TunInterface!)) return ServerCheck.NotPossible;
            await tcp.ConnectAsync(ip, port, cts.Token); if (tlsName is null) return ServerCheck.Answered; stage = ServerCheck.NoHandshake;
            using var tls = new System.Net.Security.SslStream(tcp.GetStream(), false, (_, _, _, _) => true); await tls.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions { TargetHost = tlsName }, cts.Token); return ServerCheck.Answered;
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException || e is OperationCanceledException && !ct.IsCancellationRequested) { return stage; }
    }

    /// Starts the loopback relay of the bundle's sing-box towards the pinned server address; `Ready` completes when it listens. naive is launched
    /// meanwhile (the relay needs ~0.4 s on win10, about what naive needs to open its own listener), so the relay adds next to nothing to the start.
    RunningRelay StartNaiveRelay(string address, int serverPort, CancellationToken ct, int samePort = 0)
    {
        int port = samePort > 0 ? samePort : NaiveRelay.FreePort(); var clock = System.Diagnostics.Stopwatch.StartNew();
        var cfg = Write("naive-relay.json", NaiveRelay.Config(port, address, serverPort, _movedServer && TunInterface is { } tun ? PhysicalUplink.CardPast(address, tun) ?? throw new SessionException("TunnelNotReady", "не найдена сетевая карта, через которую выйти мимо TUN", Array.Empty<string>()) : null));
        var relay = Launch("naive-relay", bundle.SingBox, "run", "--disable-color", "-c", cfg);
        async Task WaitReady()
        {
            try { await Readiness.WaitTcpAsync("127.0.0.1", port, relay.Exited, TimeSpan.FromSeconds(10), "NaiveProxy relay", ct); }
            finally { try { File.Delete(cfg); } catch (IOException) { } }
            Emit("log", $"[naive][stage=relay] ретранслятор sing-box готов за {clock.ElapsedMilliseconds} мс: молчащее подключение к серверу получает новые попытки через 1 и 2,5 с");
        }
        return new RunningRelay(relay, port, WaitReady());
    }

    /// The addresses of the NaiveProxy / Hysteria server go into the TUN's `route_exclude_address` (see `HelperOutsideTun`). Resolved through the same trusted DNS as the pin a moment later (cached), before the TUN
    /// exists. Nothing is excluded without a TUN, without an answer, or when the WARP entry leads the helper into its hop.
    async Task KeepHelperServerOutOfTunAsync(JsonObject plan, string outcome, CancellationToken ct)
    {
        if (dns is null || plan["singbox_config"] is not JsonObject config) return;
        var (host, exe, name) = outcome switch
        {
            "naive_sidecar" => (plan["naive_sidecar"]?["server_host"]?.ToString() ?? "", bundle.Naive, "NaiveProxy"),
            "hysteria_sidecar" => (plan["hysteria_sidecar"]?["config"]?["server"]?.ToString() is { Length: > 0 } server ? Kvn.Import.UrlSplit.Parse(server).Hostname ?? "" : "", bundle.Hysteria, "Hysteria"),
            _ => ("", "", ""),
        };
        if (host.Length == 0 || !(config["inbounds"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Any(i => i["type"]?.ToString() == "tun")) return;
        IReadOnlyList<string> addresses;
        try { addresses = (await dns.ResolveAsync(host, ct: ct)).Addresses.ToList(); }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException) { Emit("log", $"[tun] адрес сервера {name} не узнан заранее: его соединение пойдёт через правило программы"); return; }
        int added = Kvn.Runtime.HelperOutsideTun.Apply(config, exe, addresses);
        Emit("log", added > 0 ? $"[tun] сервер {name} вне TUN: адресов {added}, соединение помощника идёт мимо адаптера" : $"[tun] сервер {name} остаётся в TUN (вход через WARP или адрес не известен)");
    }

    /// The trusted address naive is pinned to for this attempt, or null (nothing pinned: the name is left for naive to resolve).
    async Task<AddressPin?> PinNaiveAddressAsync(string serverHost, string? retryAddress, CancellationToken ct)
    {
        if (dns is null || serverHost.Length == 0 || System.Net.IPAddress.TryParse(serverHost, out _)) return null;   // an address given as a literal needs no pin (a strict family with a literal of the other family is checked by the caller's plan)
        try
        {
            // Beside a running TUN the question itself must go past it: inside, it went out through the exit of our own server, which lets nobody to the public resolvers, and the address of ANOTHER server was never learnt (win10, 2027-01-01).
            BootstrapResolution? straight = null; if (TunInterface is not null) try { straight = new(await OwnTraffic.ResolveDohAsync(serverHost).WaitAsync(TimeSpan.FromSeconds(10), ct), "doh"); } catch (Exception e) when (e is IOException or HttpRequestException or TimeoutException || e is TaskCanceledException && !ct.IsCancellationRequested) { }
            var resolved = straight is { Addresses.Count: > 0 } ? straight : await dns.ResolveAsync(serverHost, ct: ct);
            if (resolved.Source == "system") { if (StrictFamily is { } sf) throw new SessionException("FamilyUnavailable", $"Только IPv{sf}: адрес сервера не удалось узнать через доверенный DNS, а без него семейство не закрепить", Array.Empty<string>()); return null; }
            var pin = ServerFamily.Pin(serverHost, OfStrictFamily(serverHost, resolved.Addresses), Ipv6First || StrictFamily == 6, retryAddress, ServerFamily.Memory);
            return pin is null ? null : pin with { Source = resolved.Source };
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException) { return null; }
    }

    /// «IPv6 first»: the trusted IPv6 address is pinned first and a server that does not answer over it in this long is tried over IPv4 (the Hysteria2 helper uses the same window).
    public static readonly TimeSpan Ipv6FamilyWindow = TimeSpan.FromSeconds(4);
    /// The network has IPv6 and the setting is on: the app's own pinned addresses (Naive, Hysteria, Amnezia) try IPv6 first, like the cores' own race.
    public bool Ipv6First { get; init; }
    /// «Только IPv4» (4) / «Только IPv6» (6): the app-pinned helpers (Naive, Hysteria, Amnezia) get an address of THAT family only, never the other one, and a server with no such address is refused with a plain message. No fallback, no write to the family memory.
    public int? StrictFamily { get; init; }
    /// The addresses of the strict family (all of them when not strict); a server that has none is a refusal that names the family.
    IEnumerable<string> OfStrictFamily(string host, IEnumerable<string> addresses)
    {
        if (StrictFamily is not { } f) return addresses;
        var list = addresses.Where(a => System.Net.IPAddress.TryParse(a, out var ip) && (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 6 : 4) == f).ToList();
        if (list.Count == 0) throw new SessionException("FamilyUnavailable", $"Только IPv{f}: у сервера нет адреса IPv{f} ({(f == 6 ? "в DNS нет записи AAAA" : "в DNS нет записи A")}), подключиться по другому семейству в этом режиме нельзя", Array.Empty<string>());
        return list;
    }
    /// The family (4 or 6) of the address the connection to the server is pinned to, or null when the app did not pin one.
    public int? PinnedFamily { get; private set; }

    /// How long the first WireGuard handshake is waited for: attempts go out at about 0, 5 and 10 s (Python measured; 20 s made users stare at "connecting").
    public static readonly TimeSpan DefaultAmneziaHandshakeWait = TimeSpan.FromSeconds(12);
    /// The words of the wait for the server's answer to the handshake; the reports know an unanswered handshake by them.
    public const string AmneziaHandshake = "Amnezia (рукопожатие WireGuard)";
    /// The wait of THIS connect for the WireGuard handshake (tests shorten it).
    public TimeSpan AmneziaHandshakeWait { get; set; } = DefaultAmneziaHandshakeWait;

    (string Host, int Port)[] _amneziaWave = { ("www.google.com", 443), ("connectivitycheck.gstatic.com", 443), ("cp.cloudflare.com", 443) }; string? _pastTun;
    static readonly (string Host, int Port)[] PlainAddresses = { ("1.1.1.1", 443), ("8.8.8.8", 443) };

    /// Does this WireGuard/AmneziaWG server answer again: the helper started for a moment beside the running connection, the handshake and one TCP connection through the server. Its own socket is bound to the network card, so our own TUN
    /// (`ownTun`) does not carry it. Used for the way back to the person's own server only, which until 1.0.30 could never return to such a server. Returns the time of the handshake, throws what a connect would throw.
    public static async Task<TimeSpan> CheckAmneziaAsync(CoreBundle bundle, string directory, BootstrapDns? dns, JsonObject sidecar, string? ownTun, bool ipv6First, int? family, CancellationToken ct)
    {
        var session = new ConnectionSession(bundle, directory, dns) { Ipv6First = ipv6First, StrictFamily = family, _pastTun = ownTun, _amneziaWave = PlainAddresses };
        session._job = new JobObject(); CollectSecrets(sidecar, session._redactor); var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await session.StartAmneziaAsync(sidecar, ct); var took = clock.Elapsed; int port = sidecar["relay_port"]!.GetValue<int>(); string user = sidecar["relay_username"]!.ToString(), pass = sidecar["relay_password"]!.ToString();
            foreach (var (host, p) in PlainAddresses) if (await Socks5Probe.ConnectAsync(port, user, pass, host, p, TimeSpan.FromSeconds(6), ct)) return took;
            throw new SessionException("CoreError", "рукопожатие есть, данные через сервер не идут", Array.Empty<string>());
        }
        finally { await session.TearDownAsync(); }
    }

    /// zapret-amnezia.exe: the config goes to its stdin as one JSON line, it answers with JSON-line events; the loopback SOCKS5 relay is its front.
    async Task StartAmneziaAsync(JsonObject sc, CancellationToken ct)
    {
        var payload = (JsonObject)sc["config"]!.DeepClone();
        int relayPort = sc["relay_port"]!.GetValue<int>(); string user = sc["relay_username"]!.ToString(), pass = sc["relay_password"]!.ToString(), targetRef = sc["context"]?["ref"]?.ToString() ?? "";
        const int session = 1, target = 1;
        // Peer names become addresses before the core starts: the core would ask the physical adapter's plain DNS, which providers intercept and spoof.
        // The trusted path first (DoH by IP, then the system resolver, then the remembered address); a name that stays unresolved is left to the core.
        string? firstV4 = null, raceHost = null; PinnedFamily = null;
        var peers = (payload["endpoint"]?["peers"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
        // The race of the first handshake over both families (the helper's `race_address`) only for a single peer, like the helper itself checks.
        bool race = Ipv6First && peers.Count == 1;
        foreach (var peer in peers)
        {
            var host = peer["address"]?.ToString()?.Trim() ?? ""; if (host.Length == 0) continue;
            if (!System.Net.IPAddress.TryParse(host, out var literal))
            {
                try
                {
                    using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct); dnsCts.CancelAfter(TimeSpan.FromSeconds(8));
                    IEnumerable<string> found = dns is not null ? (await dns.ResolveAsync(host, ct: dnsCts.Token)).Addresses
                        : (await System.Net.Dns.GetHostAddressesAsync(host, dnsCts.Token)).Select(a => a.ToString());
                    var ordered = ServerFamily.OrderAddresses(host, OfStrictFamily(host, found), race || StrictFamily == 6, ServerFamily.Memory).ToList();
                    if (ordered.Count == 0) continue; peer["address"] = ordered[0]; literal = System.Net.IPAddress.Parse(ordered[0]);
                    if (race && ServerFamily.OtherFamily(ordered, ordered[0]) is { } other) { peer["race_address"] = other; raceHost = host; if (firstV4 is null && !other.Contains(':')) firstV4 = other; }
                }
                catch (Exception e) when (e is System.Net.Sockets.SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested) { continue; }
            }
            if (firstV4 is null && literal.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) firstV4 = literal.ToString();
        }
        var uplink = await PhysicalUplink.ResolveAsync(firstV4, ct: ct, ownTun: _pastTun);
        _wireGuardCard = (uplink.InterfaceIndex, firstV4); payload["interface_index"] = uplink.InterfaceIndex; payload["bootstrap_dns"] = new JsonArray(uplink.Dns.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray());
        payload["session_generation"] = session; payload["target_generation"] = target; payload["target_ref"] = targetRef;

        var reader = new AmneziaEventReader(session, target, targetRef);
        var relayReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handshake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var proc = Launch("amnezia", bundle.Amnezia, true);
        proc.Line += (_, line) =>
        {
            var e = reader.Read(line); if (e is null) return;
            switch (e.Kind)
            {
                case AmneziaEventKind.RelayReady: relayReady.TrySetResult(); break;
                case AmneziaEventKind.AddressFamily:
                {
                    int answered = e.Json is not null && e.Json.TryGetPropertyValue("family", out var fv) && fv is JsonValue fval && fval.TryGetValue<int>(out var fam) ? fam : 0;
                    if (answered is not (4 or 6)) break;
                    PinnedFamily = answered; Emit("log", $"[amnezia][stage=address_family] сервер ответил по {(answered == 6 ? "IPv6" : "IPv4")}, оставлено на этот сеанс");
                    if (raceHost is not null) ServerFamily.Memory.Succeeded(raceHost, answered); break;
                }
                case AmneziaEventKind.Stats: if (AmneziaEventReader.HandshakeDone(e)) handshake.TrySetResult(); break;
                case AmneziaEventKind.Fatal or AmneziaEventKind.HandshakeFailed: failed.TrySetResult($"[stage={e.Stage}] {e.Raw}"); break;
            }
        };
        await proc.WriteLineAsync(payload.ToJsonString());   // the config holds the private key: it never touches the disk
        async Task Await(Task what, TimeSpan limit, string label)
        {
            var done = await Task.WhenAny(what, failed.Task, proc.Exited, Task.Delay(limit, ct)); ct.ThrowIfCancellationRequested();
            if (done == what) return;
            if (done == failed.Task) throw new SessionException("CoreError", "Amnezia: " + failed.Task.Result, proc.Log.Tail(8).ToArray());
            if (done == proc.Exited) throw new CoreExitedException("Amnezia", proc.Exited.Result);
            throw new ReadinessTimeoutException(label, limit);
        }
        await Await(relayReady.Task, TimeSpan.FromSeconds(10), "Amnezia (локальный релей)");
        await Readiness.WaitTcpAsync("127.0.0.1", relayPort, proc.Exited, TimeSpan.FromSeconds(10), "Amnezia (SOCKS)", ct);
        // The handshake is lazy: it starts with the first traffic, so send some. The wave only triggers it; the helper's own stats prove it.
        foreach (var (host, port) in _amneziaWave)
            _ = Socks5Probe.ConnectAsync(relayPort, user, pass, host, port, TimeSpan.FromSeconds(8), ct);
        var handshakeClock = System.Diagnostics.Stopwatch.StartNew(); ServerAsked?.Invoke();
        await Await(handshake.Task, AmneziaHandshakeWait, AmneziaHandshake); EntryAnswerMs ??= handshakeClock.ElapsedMilliseconds;
        Emit("log", $"[amnezia][stage=handshake] рукопожатие за {handshakeClock.Elapsed.TotalSeconds:0.0} с (предел {AmneziaHandshakeWait.TotalSeconds:0} с)");   // the real times of healthy lines: evidence for the limit
    }

    /// How long a LIVING sing-box may take to come up. In TUN mode Windows installs the adapter first and everything behind it waits: 15 to 29 s on an overloaded PC (measured 2026-12-26). The old limit of 20 s killed a start that was about to succeed and began again from nothing, with the half made adapter
    /// still to be released (2 of 6 starts failed that way). A core that exits by itself is seen at once and restarted as before.
    static TimeSpan FrontWait(bool tun) => TimeSpan.FromSeconds(tun ? 45 : 20);

    /// sing-box front. In TUN mode: honour the restart gap, wait for the adapter, and retry a few times while Windows releases the previous one.
    async Task StartFrontAsync(string configPath, int clashApiPort, CancellationToken ct)
    {
        int attempts = TunInterface is null ? 1 : 3;
        for (int attempt = 1; ; attempt++)
        {
            if (TunInterface is not null)
            {
                TimeSpan wait; lock (TunGate) wait = _lastTunStopUtc + TunRestartGap - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            }
            var sing = Launch("sing-box", bundle.SingBox, "run", "-c", configPath, "-D", bundle.Directory); var patience = FrontWait(TunInterface is not null);
            try
            {
                using (Kvn.Domain.Tracing.Timed("подключение", "sing-box: ждём порты и API", detailMs: 0, slowMs: 8000)) {
                await Readiness.WaitTcpAsync("127.0.0.1", SocksPort, sing.Exited, patience, "sing-box (SOCKS)", ct);
                await Readiness.WaitTcpAsync("127.0.0.1", HttpPort, sing.Exited, patience, "sing-box (HTTP)", ct);
                if (InternalHttpPort != HttpPort) await Readiness.WaitTcpAsync("127.0.0.1", InternalHttpPort, sing.Exited, patience, "sing-box (HTTP, app)", ct);
                if (clashApiPort > 0) await Readiness.WaitHttpOkAsync($"http://127.0.0.1:{clashApiPort}/version", sing.Exited, patience, "sing-box (API)", ct);
                if (TunInterface is not null) await Readiness.WaitTunUpAsync(TunInterface, sing.Exited, patience, ct); }
                return;
            }
            catch (Exception e) when (e is CoreExitedException or ReadinessTimeoutException && attempt < attempts && !ct.IsCancellationRequested)
            {
                Emit("retry", $"sing-box: попытка {attempt} не удалась ({e.Message}); жду освобождения TUN-адаптера");
                await sing.StopAsync(); lock (_cores) _cores.Remove(sing); await Readiness.WaitTunGoneAsync(TunInterface!, TimeSpan.FromSeconds(10));
                lock (TunGate) _lastTunStopUtc = DateTime.UtcNow;
            }
        }
    }

    TunnelProbe? _probe;
    /// One real HTTP request through the tunnel (the local HTTP proxy), a second site when the first does not answer (`TunnelProbe`): proves the chain works end to end and measures its latency.
    /// The UI uses it for the "connected" confirmation and as an honest ping through the tunnel.
    public async Task<TimeSpan> ProbeAsync(TimeSpan? timeout = null, CancellationToken ct = default, IReadOnlyList<string>? sites = null)
    {
        if (State != SessionState.Connected) throw new InvalidOperationException("Соединение не установлено");
        // The request below hands its NAME to the server (the exit resolves it), so it never touches the core's own DNS, which every program in TUN mode needs: a line whose DNS is dead looked alive
        // while every new site hung (field report 2026-12-03, owner: such a line is dead, switch). The core's DNS router is asked in parallel through its control API.
        var dnsCheck = ClashApiPort > 0 && ProbeDns ? DnsProbeAsync(ClashApiPort, timeout ?? TimeSpan.FromSeconds(12), ct) : Task.CompletedTask;
        _ = dnsCheck.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);   // observed even when the request below fails first
        using var http = new HttpClient(new HttpClientHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{InternalHttpPort}"), UseProxy = true }) { Timeout = Timeout.InfiniteTimeSpan };   // the limit is the probe's own, for both sites together
        _probe ??= new TunnelProbe(line => Emit("log", "[probe] " + line));
        var elapsed = await _probe.AskAsync(sites ?? TunnelProbe.Sites, timeout ?? TimeSpan.FromSeconds(20), async (site, stop) => { using var reply = await http.GetAsync(site, HttpCompletionOption.ResponseHeadersRead, stop); return LineStatus(reply); }, ct: ct);
        await dnsCheck; return elapsed;
    }

    /// Three sites of three owners for `Kvn.Outage.SickExit`: asked at once, each through a connection of its own.
    /// What a reply of a check site is worth. Any word of the site itself went there and back through the line: Cloudflare asks the address of many exits for a proof of a person (`403`, «Just a moment…», 9 of our 19 exits on 2026-12-31), and until 1.0.41 that counted
    /// as no answer: one site was «silent» for ever and a single slow one more took a working server out for an hour. A web server names itself in `Server`; the front on this PC, which answers 502 when it cannot reach anybody, does not.
    public static int LineStatus(HttpResponseMessage reply) => (int)reply.StatusCode >= 400 && (reply.Headers.Contains("Server") || reply.Headers.Contains("cf-ray")) ? 204 : (int)reply.StatusCode;
    /// Does the client of the server (NaiveProxy, Hysteria, Amnezia, Xray) carry a request that is given to it directly, past the front of the tunnel? True while no request through the tunnel is answered = something between the two is broken on
    /// this PC, and the server has nothing to do with it (until 1.0.33 the front could lead a NaiveProxy line to a port where nobody listened, and every such session was reported as a dead server). Null = this connection has no client of its own.
    public async Task<bool?> ClientAnswersAsync(TimeSpan limit, CancellationToken ct)
    {
        if (State != SessionState.Connected || ServerDialsPaused || new[] { "naive_sidecar", "hysteria_sidecar", "amnezia_sidecar", "xray_sidecar" }.Select(k => _plan?[k] as JsonObject).FirstOrDefault(x => x is not null) is not { } sc || sc["relay_port"] is not JsonValue v || !v.TryGetValue<int>(out var port)) return null;
        if (_naivePorts is { } places) port = places[_naiveAt]; string user = sc["relay_username"]?.ToString() ?? "", pass = sc["relay_password"]?.ToString() ?? ""; if (user.Length == 0) return null;
        var asked = HttpsEndpoints.Take(2).Select(e => Socks5Probe.HttpsAsync(port, user, pass, e.Host, e.Path, limit, ct)).ToList();
        while (asked.Count > 0) { var done = await Task.WhenAny(asked); asked.Remove(done); try { if (await done is null) return true; } catch (Exception) when (!ct.IsCancellationRequested) { } }
        return false;
    }
    /// How long the first of the three sites took to answer through the line, null = none within `limit`. Without the question to the core's DNS: that one has a short limit of its own (about 6 s), and on a slow path it fails while the sites open.
    public async Task<TimeSpan?> FirstSiteAsync(TimeSpan limit, CancellationToken ct)
    {
        if (State != SessionState.Connected) throw new InvalidOperationException("Соединение не установлено");
        using var http = new HttpClient(new HttpClientHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{InternalHttpPort}"), UseProxy = true }) { Timeout = Timeout.InfiniteTimeSpan };
        try { return await new TunnelProbe().AskAsync(CheckSites.Asked, limit, async (site, stop) => { using var reply = await http.GetAsync(site, HttpCompletionOption.ResponseHeadersRead, stop); return LineStatus(reply); }, ct: ct); }
        catch (SessionException) { return null; }
    }
    /// How many of three sites say nothing through the line within `limit`. One answer is not enough here: a sick exit always answers for some addresses. The names go to the exit, so our DNS has no part in it.
    public async Task<int> SilentSitesAsync(TimeSpan limit, CancellationToken ct)
    {
        if (State != SessionState.Connected) throw new InvalidOperationException("Соединение не установлено");
        using var http = new HttpClient(new HttpClientHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{InternalHttpPort}"), UseProxy = true }) { Timeout = limit };
        async Task<bool> Silent(string site) { try { using var reply = await http.GetAsync(site, HttpCompletionOption.ResponseHeadersRead, ct); return LineStatus(reply) >= 400; } catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested) { return true; } }
        return (await Task.WhenAll(CheckSites.Asked.Select(Silent))).Count(x => x);
    }

    /// The switch (engineering rule 5): off leaves the probe as it was before 0.9.12.
    public static bool ProbeDns { get; set; } = true;
    /// Large real domains; a fresh label in front of one makes every probe a new name, so no cache answers and the query takes the default route (the DNS through the server).
    static readonly string[] DnsProbeDomains = { "wikipedia.org", "github.com", "mozilla.org", "python.org", "debian.org", "kernel.org" };

    /// One query through the core's DNS router (`GET /dns/query` of the control API, the same rules programs get). Any answer, «no such name» included, proves the DNS path works; the core answers
    /// HTTP 500 when its DNS gave no answer in its own time limit.
    static async Task DnsProbeAsync(int clashApiPort, TimeSpan timeout, CancellationToken ct)
    {
        var name = $"kvn{Guid.NewGuid().ToString("N")[..10]}.{DnsProbeDomains[Random.Shared.Next(DnsProbeDomains.Length)]}";
        using var api = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = timeout };
        HttpResponseMessage reply;
        try { reply = await api.GetAsync($"http://127.0.0.1:{clashApiPort}/dns/query?name={name}&type=A", ct); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { throw new SessionException("ProbeFailed", "Проверка DNS через туннель: нет ответа", Array.Empty<string>(), e); }
        using (reply) if (!reply.IsSuccessStatusCode) throw new SessionException("ProbeFailed", $"Проверка DNS через туннель: DNS сервера не ответил (HTTP {(int)reply.StatusCode})", Array.Empty<string>());
    }

    /// `tunnel_dns` of a report (reports v4): the same query as the start's DNS probe, its outcome as a probe result instead of an exception. HTTP 200 (any answer, «no such name» included) proves the core's DNS path; the core answers
    /// 500 when its resolver gave nothing in its own limit (`timeout`); the control API itself not answering proves nothing about the path (`unknown`).
    public static async Task<string> TunnelDnsResultAsync(int clashApiPort, TimeSpan timeout)
    {
        if (clashApiPort <= 0) return "unknown";
        var name = $"kvn{Guid.NewGuid().ToString("N")[..10]}.{DnsProbeDomains[Random.Shared.Next(DnsProbeDomains.Length)]}";
        using var api = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = timeout };
        try { using var reply = await api.GetAsync($"http://127.0.0.1:{clashApiPort}/dns/query?name={name}&type=A"); return reply.IsSuccessStatusCode ? "answered" : (int)reply.StatusCode == 500 ? "timeout" : "unknown"; }
        catch (TaskCanceledException) { return "timeout"; }
        catch (HttpRequestException) { return "unknown"; }
    }

    /// After the start: any core that exits ends the session at once (Python only noticed through the Qt process signals of each manager).
    async Task WatchAsync(CancellationToken ct)
    {
        ManagedProcess? dead = null;
        while (dead is null)
        {
            var changed = _coresChanged.Task; ManagedProcess[] cores; lock (_cores) cores = _cores.ToArray();
            await Task.WhenAny(cores.Select(c => (Task)c.Exited).Append(changed));
            if (ct.IsCancellationRequested || State != SessionState.Connected) return;
            lock (_cores) dead = cores.FirstOrDefault(c => c.Exited.IsCompleted && _cores.Contains(c));   // a relay the app itself stopped has left the list: the watch goes on with the others
            if (dead is null && !changed.IsCompleted) await Task.WhenAny(changed, Task.Delay(200, CancellationToken.None));
        }
        State = SessionState.Failed; Emit("failed", Kvn.Domain.SessionEnd.Describe(dead.Name, dead.Exited.Result));
    }

    async Task TearDownAsync()
    {
        using var teardown = Kvn.Domain.Tracing.Timed("подключение", "остановка ядер", detailMs: 0, slowMs: 3000);
        _watchCts?.Cancel();
        ManagedProcess[] helpers; lock (_helpers) { helpers = _helpers.ToArray(); _helpers.Clear(); }
        ManagedProcess[] cores; lock (_cores) cores = _cores.ToArray();
        // Every process is killed at once and all of them are waited for together: one after another a stubborn one cost its whole wait before the next was even asked (8 s to stop Naive + sing-box on the owner's PC), and a switch of server pays that every time.
        if (_draining is { } left) { _draining = null; cores = cores.Concat(left.Cores).ToArray(); }
        foreach (var c in cores) c.CloseInput();   // closing stdin is the Amnezia helper's graceful stop
        await Task.WhenAll(helpers.Concat(cores).Select(c => c.DisposeAsync().AsTask()));
        lock (_cores) _cores.Clear(); _job?.Dispose(); _job = null;
        if (TunInterface is not null)
        {
            var (gone, ms) = await Readiness.WaitTunGoneAsync(TunInterface, TimeSpan.FromSeconds(15)); lock (TunGate) _lastTunStopUtc = DateTime.UtcNow;
            TunGoneAfterMs = gone ? ms : -1; Emit(gone ? "stop" : "warn", gone ? $"TUN-адаптер исчез через {ms} мс" : $"TUN-адаптер {TunInterface} всё ещё виден через {ms} мс");
        }
        try { if (Directory.Exists(runtimeDirectory)) Directory.Delete(runtimeDirectory, true); } catch (IOException) { } // configs hold secrets
    }

    public async Task StopAsync()
    {
        if (State == SessionState.Idle) return;
        State = SessionState.Stopping; await TearDownAsync(); State = SessionState.Idle; Emit("stopped", "соединение остановлено");
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
