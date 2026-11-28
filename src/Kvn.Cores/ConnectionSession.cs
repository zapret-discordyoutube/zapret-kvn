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

/// One connection: starts the native sidecar, then the sing-box front, waits for real readiness, and watches every core for the rest of the
/// session. Everything runs inside one job object, so no core outlives the app. Start is one async method with cancellation (no generator steps).
public sealed class ConnectionSession(CoreBundle bundle, string runtimeDirectory) : IAsyncDisposable
{
    static readonly HashSet<string> SecretKeys = new() { "password", "pass", "private_key", "pre_shared_key", "header_protection_key", "publicKey", "shortId", "id", "obfs_password", "secret" };
    readonly List<ManagedProcess> _cores = new(); readonly SecretRedactor _redactor = new(); JobObject? _job; CancellationTokenSource? _watchCts;
    public SessionState State { get; private set; } = SessionState.Idle;
    public int SocksPort { get; private set; }
    public int HttpPort { get; private set; }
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

    ManagedProcess Launch(string name, string exe, params string[] args) => Launch(name, exe, false, args);

    ManagedProcess Launch(string name, string exe, bool redirectStdin, params string[] args)
    {
        var p = ManagedProcess.Start(name, exe, args, Path.GetDirectoryName(exe)!, _job!, _redactor, redirectStdin);
        p.Line += (n, l) => Emit("log", $"[{n}] {l}"); lock (_cores) _cores.Add(p); Emit("start", $"{name} запущен"); return p;
    }

    public async Task StartAsync(JsonObject plan, CancellationToken ct = default)
    {
        if (State is not (SessionState.Idle or SessionState.Failed)) throw new InvalidOperationException("Сессия уже запущена");
        State = SessionState.Starting; _job = new JobObject(); _cores.Clear(); CollectSecrets(plan, _redactor);
        try
        {
            var outcome = plan["outcome"]?.ToString();
            if (outcome is not ("hybrid_xray_sidecar" or "hysteria_sidecar" or "amnezia_sidecar" or "naive_sidecar" or "native_singbox"))
                throw new SessionException("NotSupported", $"План «{outcome}» ещё не поддержан запуском", Array.Empty<string>());
            var front = Write("sing-box.json", plan["singbox_config"]!);
            SocksPort = plan["socks_port"]!.GetValue<int>(); HttpPort = plan["http_port"]!.GetValue<int>(); int clash = plan["clash_api_port"]?.GetValue<int>() ?? 0;
            TunInterface = plan["singbox_config"]!["inbounds"] is JsonArray ins ? ins.OfType<JsonObject>().FirstOrDefault(i => i["type"]?.ToString()?.ToLowerInvariant() == "tun")?["interface_name"]?.ToString() : null;
            // The front does not need the relay to be listening (its outbound connects lazily), so both come up at the same time: the start takes
            // the slower of the two instead of their sum. The first failure cancels the other.
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var sidecarTask = StartSidecarAsync(plan, outcome, both.Token);
            var frontTask = StartFrontAsync(front, clash, both.Token);
            try { await Task.WhenAll(sidecarTask, frontTask); }
            catch { both.Cancel(); try { await Task.WhenAll(sidecarTask, frontTask); } catch { } throw (sidecarTask.IsFaulted ? sidecarTask : frontTask.IsFaulted ? frontTask : sidecarTask.IsCanceled ? sidecarTask : frontTask).Exception?.InnerException ?? new OperationCanceledException(ct); }
            State = SessionState.Connected; Emit("connected", "соединение поднято");
            _watchCts = new CancellationTokenSource(); var watchToken = _watchCts.Token; _ = Task.Run(() => WatchAsync(watchToken));   // detached from the caller's context (see ConnectionService)
        }
        catch (OperationCanceledException) { await TearDownAsync(); State = SessionState.Idle; throw; }
        catch (Exception e)
        {
            var tail = Tail(); await TearDownAsync(); State = SessionState.Failed;
            if (e is SessionException) throw;
            throw new SessionException(e is CoreExitedException ? "CoreExited" : e is ReadinessTimeoutException ? "NotReady" : "StartFailed", e.Message, tail, e);
        }
    }

    /// The native core that owns the protocol, up and ready (its loopback relay accepts connections).
    async Task StartSidecarAsync(JsonObject plan, string outcome, CancellationToken ct)
    {
        ManagedProcess sidecar;
        switch (outcome)
        {
            case "hybrid_xray_sidecar":
            {
                var sc = plan["xray_sidecar"]!.AsObject(); var cfg = Write("xray.json", sc["config"]!);
                sidecar = Launch("xray", bundle.Xray, "run", "-c", cfg);
                await Readiness.WaitTcpAsync("127.0.0.1", sc["relay_port"]!.GetValue<int>(), sidecar.Exited, TimeSpan.FromSeconds(15), "Xray", ct);
                break;
            }
            case "hysteria_sidecar":
            {
                var sc = plan["hysteria_sidecar"]!.AsObject(); var cfg = Write("hysteria.json", sc["config"]!);
                // `lazy: true`: the remote handshake happens on the first request, so readiness of the relay listener is what can be awaited here.
                sidecar = Launch("hysteria", bundle.Hysteria, "--config", cfg, "--disable-update-check", "--log-level", "info", "client");
                await Readiness.WaitTcpAsync("127.0.0.1", sc["relay_port"]!.GetValue<int>(), sidecar.Exited, TimeSpan.FromSeconds(15), "Hysteria", ct);
                break;
            }
            case "naive_sidecar": await StartNaiveAsync(plan["naive_sidecar"]!.AsObject(), ct); break;
            case "native_singbox": break;   // sing-box owns the protocol itself: there is no sidecar to start
            default: await StartAmneziaAsync(plan["amnezia_sidecar"]!.AsObject(), ct); break;
        }
    }

    /// How long a NaiveProxy key gets to carry its first HTTPS request (a node needs a moment after a key is issued; 25 s, not more: a wrong or
    /// expired key must not hold a connect for over a minute with no word).
    public static readonly TimeSpan NaiveReadyWait = TimeSpan.FromSeconds(25);
    static readonly (string Host, string Path)[] HttpsEndpoints = { ("www.google.com", "/generate_204"), ("connectivitycheck.gstatic.com", "/generate_204"), ("cp.cloudflare.com", "/generate_204") };

    /// The stock naive client as a loopback SOCKS5 helper. Its config holds the key's secret, so the file exists only while the process starts
    /// (naive reads it at launch) and is deleted as soon as the relay listens or the start fails. Ready = one HTTPS request through naive reached
    /// the internet, which proves the key is accepted and the path works (a bare listener proves neither).
    async Task StartNaiveAsync(JsonObject sc, CancellationToken ct)
    {
        var config = (JsonObject)sc["config"]!.DeepClone(); config.TryAdd("log", "");   // an empty path = the console: the manager reads errors from the pipe
        int relayPort = sc["relay_port"]!.GetValue<int>(); string user = sc["relay_username"]!.ToString(), pass = sc["relay_password"]!.ToString();
        // TODO(M4): Python hands naive the server address from the trusted DoH (`host-resolver-rules`); until that is ported naive resolves the name itself.
        var cfg = Write("naive.json", config); ManagedProcess proc;
        try
        {
            proc = Launch("naive", bundle.Naive, cfg);
            await Readiness.WaitTcpAsync("127.0.0.1", relayPort, proc.Exited, TimeSpan.FromSeconds(15), "NaiveProxy (SOCKS)", ct);
        }
        finally { try { File.Delete(cfg); } catch (IOException) { } }
        var errors = new Dictionary<string, string>(); var deadline = DateTime.UtcNow + NaiveReadyWait; int turn = 0;
        while (DateTime.UtcNow < deadline)
        {
            if (proc.Exited.IsCompleted) throw new CoreExitedException("NaiveProxy", proc.Exited.Result);
            var (host, path) = HttpsEndpoints[turn++ % HttpsEndpoints.Length];
            var outcome = await Socks5Probe.HttpsAsync(relayPort, user, pass, host, path, TimeSpan.FromSeconds(4), ct);
            if (outcome is null) return;
            errors[host] = outcome; await Task.Delay(1000, ct);
        }
        throw new SessionException("TunnelNotReady", "Ни один запрос не прошёл через сервер NaiveProxy: " + string.Join("; ", errors.Select(e => $"{e.Key}: {e.Value}")), proc.Log.Tail(8).ToArray());
    }

    /// How long the first WireGuard handshake is waited for: attempts go out at about 0, 5 and 10 s (Python measured; 20 s made users stare at "connecting").
    public static readonly TimeSpan AmneziaHandshakeWait = TimeSpan.FromSeconds(12);

    /// zapret-amnezia.exe: the config goes to its stdin as one JSON line, it answers with JSON-line events; the loopback SOCKS5 relay is its front.
    async Task StartAmneziaAsync(JsonObject sc, CancellationToken ct)
    {
        var payload = (JsonObject)sc["config"]!.DeepClone();
        int relayPort = sc["relay_port"]!.GetValue<int>(); string user = sc["relay_username"]!.ToString(), pass = sc["relay_password"]!.ToString(), targetRef = sc["context"]?["ref"]?.ToString() ?? "";
        const int session = 1, target = 1;
        // Peer names become addresses before the core starts: the core would ask the physical adapter's plain DNS, which providers intercept and spoof.
        // TODO(M3): Python resolves through DoH by IP first (bootstrap_dns); until that is ported the system resolver is used, IPv4 first.
        string? firstV4 = null;
        foreach (var peer in (payload["endpoint"]?["peers"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            var host = peer["address"]?.ToString()?.Trim() ?? ""; if (host.Length == 0) continue;
            if (!System.Net.IPAddress.TryParse(host, out var literal))
            {
                try
                {
                    using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct); dnsCts.CancelAfter(TimeSpan.FromSeconds(6));
                    var found = (await System.Net.Dns.GetHostAddressesAsync(host, dnsCts.Token)).OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1).ToList();
                    if (found.Count == 0) continue; peer["address"] = found[0].ToString(); literal = found[0];
                }
                catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException && !ct.IsCancellationRequested) { continue; }
            }
            if (firstV4 is null && literal.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) firstV4 = literal.ToString();
        }
        var uplink = await PhysicalUplink.ResolveAsync(firstV4, ct: ct);
        payload["interface_index"] = uplink.InterfaceIndex; payload["bootstrap_dns"] = new JsonArray(uplink.Dns.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray());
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
        foreach (var (host, port) in new[] { ("www.google.com", 443), ("connectivitycheck.gstatic.com", 443), ("cp.cloudflare.com", 443) })
            _ = Socks5Probe.ConnectAsync(relayPort, user, pass, host, port, TimeSpan.FromSeconds(8), ct);
        await Await(handshake.Task, AmneziaHandshakeWait, "Amnezia (рукопожатие WireGuard)");
    }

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
            var sing = Launch("sing-box", bundle.SingBox, "run", "-c", configPath, "-D", bundle.Directory);
            try
            {
                await Readiness.WaitTcpAsync("127.0.0.1", SocksPort, sing.Exited, TimeSpan.FromSeconds(20), "sing-box (SOCKS)", ct);
                await Readiness.WaitTcpAsync("127.0.0.1", HttpPort, sing.Exited, TimeSpan.FromSeconds(20), "sing-box (HTTP)", ct);
                if (clashApiPort > 0) await Readiness.WaitHttpOkAsync($"http://127.0.0.1:{clashApiPort}/version", sing.Exited, TimeSpan.FromSeconds(20), "sing-box (API)", ct);
                if (TunInterface is not null) await Readiness.WaitTunUpAsync(TunInterface, sing.Exited, TimeSpan.FromSeconds(25), ct);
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

    /// One real HTTP request through the tunnel (the local HTTP proxy): proves the chain works end to end and measures its latency.
    /// The UI uses it for the "connected" confirmation and as an honest ping through the tunnel.
    public async Task<TimeSpan> ProbeAsync(string url = "http://cp.cloudflare.com/generate_204", TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (State != SessionState.Connected) throw new InvalidOperationException("Соединение не установлено");
        using var http = new HttpClient(new HttpClientHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{HttpPort}"), UseProxy = true }) { Timeout = timeout ?? TimeSpan.FromSeconds(20) };
        var clock = System.Diagnostics.Stopwatch.StartNew(); using var reply = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if ((int)reply.StatusCode >= 400) throw new SessionException("ProbeFailed", $"Проверка через туннель: HTTP {(int)reply.StatusCode}", Tail());
        return clock.Elapsed;
    }

    /// After the start: any core that exits ends the session at once (Python only noticed through the Qt process signals of each manager).
    async Task WatchAsync(CancellationToken ct)
    {
        var any = await Task.WhenAny(_cores.Select(c => c.Exited.ContinueWith(_ => c, TaskScheduler.Default)));
        if (ct.IsCancellationRequested || State != SessionState.Connected) return;
        var dead = await any; State = SessionState.Failed; Emit("failed", $"{dead.Name} неожиданно завершился (код {dead.Exited.Result})");
    }

    async Task TearDownAsync()
    {
        _watchCts?.Cancel();
        ManagedProcess[] cores; lock (_cores) cores = _cores.OrderBy(c => c.Name == "sing-box" ? 0 : 1).ToArray();   // the front first, then the sidecars (both start at once, so list order says nothing)
        foreach (var c in cores) { c.CloseInput(); await c.DisposeAsync(); }   // closing stdin is the Amnezia helper's graceful stop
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
