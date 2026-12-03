using System.Net;
using System.Net.Sockets;
using Kvn.Cores;
using Kvn.Import;
using Kvn.Services;
using Kvn.Services.Diagnostics;
using Kvn.Services.Diagnostics.PathTest;
using Xunit;
namespace Kvn.Tests;

/// «Проверить соединение» (the C# port of the Python module a06dd17 and of the Android one). The rules are tested on the pure functions, the pass with injected steps, the steps on REAL loopback sockets, the classifier on the REAL captured naive line,
/// and the real-client step with the REAL stock naive.exe against a REAL naive host (skipped as «unproven» when the bundle or the key is missing).
[Collection("RealCores")]
public class PathTestTests
{
    static readonly PathTarget Node = new("n1", "node.example", 443, Kind: "naive"), Ctl = new("ep-control", "ctl.example", 443, Control: true, Kind: "control");
    static PathAttempt A(PathStep s, PathOutcome o, int ms = 5, string d = "") => new(s, o, ms, d, 0);
    static PathTargetResult Result(PathTarget t, PathOutcome tcp = PathOutcome.Ok, PathOutcome platform = PathOutcome.HandshakeOk, PathOutcome real = PathOutcome.TunnelUp, PathOutcome dns = PathOutcome.Ok, int n = 12) =>
        new(t, new[] { A(PathStep.Dns, dns) }.Concat(Enumerable.Range(0, n).SelectMany(_ => new[] { A(PathStep.Tcp, tcp), A(PathStep.PlatformTls, platform), A(PathStep.RealClient, real) })).ToList());
    static readonly PathTargetResult Healthy = Result(Ctl);

    // ---- verdicts ----
    [Fact] public void Everything_answered_is_ok() => Assert.Equal(PathVerdict.Ok, PathTestVerdicts.Judge(Result(Node), Healthy).Verdict);

    [Fact]
    public void A_silent_front_with_a_working_control_is_silent_after_tcp_and_counts_0_of_12()
    {
        var v = PathTestVerdicts.Judge(Result(Node, platform: PathOutcome.Silent, real: PathOutcome.Silent), Healthy);
        Assert.Equal(PathVerdict.SilentAfterTcp, v.Verdict); Assert.Equal((0, 12), (v.RealAnswered, v.RealTotal));
    }

    [Fact] public void A_failing_control_means_the_network_not_the_server() => Assert.Equal(PathVerdict.ControlAlsoFails, PathTestVerdicts.Judge(Result(Node, platform: PathOutcome.Silent, real: PathOutcome.Silent), Result(Ctl, PathOutcome.Timeout, PathOutcome.Silent, PathOutcome.Silent)).Verdict);

    [Fact]
    public void Some_answered_is_intermittent_and_fingerprint_dependence_is_named_both_ways()
    {
        var some = new PathTargetResult(Node, new[] { A(PathStep.Dns, PathOutcome.Ok) }.Concat(Enumerable.Range(0, 12).SelectMany(i => new[] { A(PathStep.Tcp, PathOutcome.Ok), A(PathStep.PlatformTls, PathOutcome.Silent), A(PathStep.RealClient, i % 4 == 0 ? PathOutcome.TunnelUp : PathOutcome.Silent) })).ToList());
        Assert.Equal(PathVerdict.Intermittent, PathTestVerdicts.Judge(some, Healthy).Verdict);
        Assert.Equal(PathVerdict.FingerprintDependent, PathTestVerdicts.Judge(Result(Node, platform: PathOutcome.HandshakeOk, real: PathOutcome.Silent), Healthy).Verdict);
        Assert.Equal(PathVerdict.FingerprintDependent, PathTestVerdicts.Judge(Result(Node, platform: PathOutcome.Silent, real: PathOutcome.TunnelUp), Healthy).Verdict);
    }

    [Fact] public void Resets_are_named_separately_from_silence() => Assert.Equal(PathVerdict.ResetAfterTcp, PathTestVerdicts.Judge(Result(Node, platform: PathOutcome.Reset, real: PathOutcome.Reset), Healthy).Verdict);

    [Fact]
    public void Tcp_never_opening_and_a_failed_dns_are_told_apart_and_a_missing_client_is_never_an_invented_answer()
    {
        Assert.Equal(PathVerdict.TcpBlocked, PathTestVerdicts.Judge(Result(Node, PathOutcome.Timeout, PathOutcome.Silent, PathOutcome.Silent), Healthy).Verdict);
        Assert.Equal(PathVerdict.DnsFailed, PathTestVerdicts.Judge(Result(Node, dns: PathOutcome.DnsFailed, n: 0), Healthy).Verdict);
        var missing = PathTestVerdicts.Judge(Result(Node, real: PathOutcome.NotRun), Healthy);
        Assert.Equal(PathVerdict.NotRun, missing.Verdict); Assert.Equal(-1, missing.RealAnswered);
    }

    // ---- classifiers ----
    [Fact]
    public void A_cut_connection_is_a_reset_on_every_platform_and_a_generic_handshake_failure_is_never_an_answer()
    {
        foreach (var code in new[] { SocketError.ConnectionReset, SocketError.ConnectionAborted })
            Assert.Equal(PathOutcome.Reset, PathTestSteps.ClassifyTls(new IOException("x", new SocketException((int)code)), false).Outcome);
        var generic = PathTestSteps.ClassifyTls(new System.Security.Authentication.AuthenticationException("handshake failure"), false);
        Assert.Equal(PathOutcome.Closed, generic.Outcome); Assert.False(generic.Outcome.Answered());
        Assert.Equal(PathOutcome.Alert, PathTestSteps.ClassifyTls(new System.Security.Authentication.AuthenticationException("The remote certificate is invalid"), certificateSeen: true).Outcome);
    }

    [Fact]
    public void Classify_on_the_real_captured_naive_output()
    {
        // a REAL line from the owner's phone, 2026-11-29
        const string real = "WARN[0011] outbound/naive[x]: naive: [1129/140640.839929:WARNING:net/tools/naive/naive_proxy_delegate.cc:193] Preamble error: ERR_TIMED_OUT";
        Assert.Equal((PathOutcome.Silent, "ERR_TIMED_OUT"), NaiveClientProbe.Classify(null, new[] { real }));
        Assert.Equal(PathOutcome.Silent, NaiveClientProbe.Classify(null, Array.Empty<string>()).Outcome);
        Assert.Equal(PathOutcome.TunnelUp, NaiveClientProbe.Classify(1, new[] { "x ERR_PROXY_AUTH_REQUESTED" }).Outcome);
        Assert.Equal(PathOutcome.TunnelUp, NaiveClientProbe.Classify(1, new[] { "x ERR_TUNNEL_CONNECTION_FAILED" }).Outcome);
        Assert.Equal(PathOutcome.Reset, NaiveClientProbe.Classify(1, new[] { "x ERR_CONNECTION_RESET" }).Outcome);
        Assert.Equal(PathOutcome.Alert, NaiveClientProbe.Classify(1, new[] { "x ERR_CERT_AUTHORITY_INVALID" }).Outcome);
        Assert.Equal(PathOutcome.Silent, NaiveClientProbe.Classify(null, new[] { "Connection 0 closed: ERR_SOCKS_CONNECTION_FAILED" }).Outcome);   // readiness noise
        Assert.Equal((PathOutcome.Closed, "socks_reply=1_no_error_token"), NaiveClientProbe.Classify(1, Array.Empty<string>()));   // no code: never promoted to a success
        Assert.Equal(PathOutcome.TunnelUp, NaiveClientProbe.Classify(0, Array.Empty<string>()).Outcome);
    }

    // ---- the pass (injected steps, no network) ----
    static PathTestRunner Runner(Func<PathTarget, int, PathOutcome> real, ProbeGate? gate = null, Func<TimeSpan>? pause = null, List<TimeSpan>? delays = null, Func<TimeSpan, CancellationToken, Task>? delay = null, int attempts = 12, Action<PathTarget>? onReal = null)
    {
        var rounds = new Dictionary<string, int>();
        Task<PathAttempt> Step(PathStep s, PathOutcome o) => Task.FromResult(A(s, o));
        return new PathTestRunner(
            (t, _) => Step(PathStep.Dns, PathOutcome.Ok), (t, _) => Step(PathStep.Tcp, PathOutcome.Ok), (t, _) => Step(PathStep.PlatformTls, t.Control ? PathOutcome.HandshakeOk : PathOutcome.Silent),
            (t, _) => { int n; lock (rounds) n = rounds[t.Ref] = rounds.GetValueOrDefault(t.Ref) + 1; onReal?.Invoke(t); return Step(PathStep.RealClient, real(t, n)); },
            gate, attempts, TimeSpan.Zero, pause ?? (() => TimeSpan.Zero), delay ?? ((d, _) => { delays?.Add(d); return Task.CompletedTask; }));
    }

    [Fact]
    public async Task A_silent_host_gets_all_twelve_rounds_and_a_healthy_host_stops_after_four()
    {
        var silent = await Runner((t, _) => t.Control ? PathOutcome.TunnelUp : PathOutcome.Silent).RunAsync(new[] { Node, Ctl }, null, default);
        Assert.Equal(12, silent.Results.First(r => r.Target == Node).Attempts.Count(a => a.Step == PathStep.RealClient));
        var v = silent.Verdicts.First(x => x.Target == Node); Assert.Equal(PathVerdict.SilentAfterTcp, v.Verdict);
        var healthy = await new PathTestRunner((t, _) => Task.FromResult(A(PathStep.Dns, PathOutcome.Ok)), (t, _) => Task.FromResult(A(PathStep.Tcp, PathOutcome.Ok)), (t, _) => Task.FromResult(A(PathStep.PlatformTls, PathOutcome.HandshakeOk)),
            (t, _) => Task.FromResult(A(PathStep.RealClient, PathOutcome.TunnelUp)), delay: (_, _) => Task.CompletedTask).RunAsync(new[] { Node }, null, default);
        Assert.Equal(4, healthy.Results.Single().Attempts.Count(a => a.Step == PathStep.RealClient)); Assert.Equal(PathVerdict.Ok, healthy.Verdicts.Single().Verdict);
    }

    [Fact]
    public async Task An_unresolved_name_stops_before_any_round()
    {
        int calls = 0;
        var outcome = await new PathTestRunner((t, _) => Task.FromResult(A(PathStep.Dns, PathOutcome.DnsFailed)), (t, _) => { calls++; return Task.FromResult(A(PathStep.Tcp, PathOutcome.Ok)); }, (t, _) => Task.FromResult(A(PathStep.PlatformTls, PathOutcome.Ok)),
            (t, _) => Task.FromResult(A(PathStep.RealClient, PathOutcome.Ok)), delay: (_, _) => Task.CompletedTask).RunAsync(new[] { Node }, null, default);
        Assert.Equal(0, calls); Assert.Equal(PathVerdict.DnsFailed, outcome.Verdicts.Single().Verdict);
    }

    [Fact]
    public async Task Servers_go_one_by_one_with_a_pause_between_them_every_probe_is_in_the_gate_journal_and_the_gate_turn_is_released()
    {
        var gate = new ProbeGate(); var delays = new List<TimeSpan>(); int active = 0, peak = 0; var order = new List<string>();
        var servers = Enumerable.Range(0, 3).Select(i => new PathTarget($"s{i}", $"s{i}.example", 443, Kind: "naive")).ToList();
        var runner = Runner((t, _) => PathOutcome.TunnelUp, gate, () => TimeSpan.FromSeconds(12), delays, attempts: 4, onReal: t => { lock (order) { if (order.Count == 0 || order[^1] != t.Ref) order.Add(t.Ref); } int a = Interlocked.Increment(ref active); int p; while (a > (p = peak) && Interlocked.CompareExchange(ref peak, a, p) != p) { } Thread.Sleep(2); Interlocked.Decrement(ref active); });
        var outcome = await runner.RunAsync(new[] { Ctl }.Concat(servers).ToList(), null, default);
        Assert.Equal(1, peak); Assert.Equal(new[] { "ep-control", "s0", "s1", "s2" }, order);   // the control host first, then the servers one by one
        Assert.Equal(2, delays.Count(d => d == TimeSpan.FromSeconds(12)));   // pauses between the three servers only, none before the first and none for the control host
        var journal = gate.Journal(); Assert.Equal(4, journal.Count); Assert.All(journal.Where(j => j.Target.StartsWith('s')), j => Assert.Equal(ProbeGate.Kind.Sweep, j.Kind));
        Assert.Equal(1, gate.Turn.CurrentCount);
        Assert.Equal(4, outcome.Results.Count);
    }

    [Fact]
    public async Task One_server_by_a_button_is_a_user_probe_and_the_real_pause_comes_from_the_gate_range()
    {
        var gate = new ProbeGate(); await Runner((t, _) => PathOutcome.TunnelUp, gate).RunAsync(new[] { Ctl, Node }, null, default);
        Assert.All(gate.Journal(), j => Assert.Equal(ProbeGate.Kind.User, j.Kind));
        for (int i = 0; i < 50; i++) { var p = ProbeGate.SweepPause().TotalSeconds; Assert.InRange(p, 10.0, 20.0); }
    }

    [Fact]
    public async Task Cancel_interrupts_a_pause_and_keeps_what_was_measured()
    {
        using var cts = new CancellationTokenSource(); var servers = Enumerable.Range(0, 3).Select(i => new PathTarget($"s{i}", $"s{i}.example", 443, Kind: "naive")).ToList();
        var runner = Runner((t, _) => PathOutcome.TunnelUp, pause: () => TimeSpan.FromSeconds(60), attempts: 4, delay: async (d, c) => { if (d == TimeSpan.FromSeconds(60)) { cts.Cancel(); } c.ThrowIfCancellationRequested(); await Task.CompletedTask; });
        var outcome = await runner.RunAsync(new[] { Ctl }.Concat(servers).ToList(), null, cts.Token);
        Assert.True(outcome.Cancelled); Assert.Equal(2, outcome.Results.Count);   // the control host and the first server; the second server never started
        Assert.Contains("CANCELLED", PathTestLog.RenderText(Env, outcome.Results, outcome.Verdicts, false, outcome.Cancelled));
    }

    [Fact]
    public async Task Cancel_in_the_middle_of_a_host_keeps_its_rounds()
    {
        using var cts = new CancellationTokenSource(); int rounds = 0;
        var runner = new PathTestRunner((t, _) => Task.FromResult(A(PathStep.Dns, PathOutcome.Ok)), (t, _) => Task.FromResult(A(PathStep.Tcp, PathOutcome.Timeout)), (t, _) => Task.FromResult(A(PathStep.PlatformTls, PathOutcome.Silent)),
            (t, _) => { if (++rounds == 2) cts.Cancel(); return Task.FromResult(A(PathStep.RealClient, PathOutcome.Silent)); }, delay: (_, c) => { c.ThrowIfCancellationRequested(); return Task.CompletedTask; });
        var outcome = await runner.RunAsync(new[] { Node }, null, cts.Token);
        Assert.True(outcome.Cancelled); Assert.Equal(2, outcome.Results.Single().Attempts.Count(a => a.Step == PathStep.RealClient));
    }

    // ---- targets ----
    static StoredServer Stored(string id, string scheme, string host, int port = 443) => new() { Id = id, Scheme = scheme, Server = host, Port = port, Name = id };

    [Fact]
    public void Targets_default_to_one_selected_server_and_all_servers_is_explicit_deduped_capped_and_naive_first()
    {
        var nodes = new[] { Stored("a", "vless", "a.example"), Stored("b", "naive", "b.example"), Stored("c", "vless", "c.example"), Stored("b2", "naive", "B.example") };
        var one = PathTestTargets.From(nodes, "c"); Assert.Equal(new[] { "ep-control", ServerAddressRegistry.NodeRef("c") }, one.Select(t => t.Ref));
        Assert.Equal("b.example", PathTestTargets.From(nodes).Last().Host);   // no selection: the first naive
        var all = PathTestTargets.From(nodes, allServers: true); Assert.Equal(new[] { "b.example", "a.example", "c.example" }, all.Skip(1).Select(t => t.Host)); Assert.True(all[0].Control);
        var many = Enumerable.Range(0, 10).Select(i => Stored($"n{i}", "naive", $"h{i}.example")).ToList(); Assert.Equal(1 + PathTestTargets.MaxServers, PathTestTargets.From(many, allServers: true).Count);
    }

    // ---- the log ----
    static readonly PathEnvironment Env = new("Zapret KVN", "0.9.0-test", 1000.0, "UTC", "ethernet", false, "naive.exe", new[] { "a note" });

    [Fact]
    public void The_log_hides_host_names_unless_asked_has_the_rule_line_and_a_jsonl_twin()
    {
        var results = new[] { Result(Ctl, n: 1), Result(Node, platform: PathOutcome.Silent, real: PathOutcome.Silent, n: 2) }; var verdicts = results.Select(r => PathTestVerdicts.Judge(r, r.Target.Control ? null : results[0])).ToList();
        var masked = PathTestLog.RenderText(Env, results, verdicts, false); var named = PathTestLog.RenderText(Env, results, verdicts, true);
        Assert.DoesNotContain("node.example", masked); Assert.Contains("== n1", masked); Assert.Contains("node.example:443", named);
        Assert.Contains("rule: the real_client step runs the stock naive client", masked); Assert.Contains("verdict=silent_after_tcp", masked); Assert.Contains("real_client=0/2", masked);
        var rows = PathTestLog.RenderJsonLines(Env, results, verdicts, false); Assert.All(rows, r => Assert.DoesNotContain("node.example", r));
        Assert.Contains(rows, r => r.Contains("\"type\":\"verdict\"") && r.Contains("\"verdict\":\"silent_after_tcp\""));
        Assert.All(rows, r => System.Text.Json.JsonDocument.Parse(r).Dispose());
    }

    // ---- steps on REAL sockets ----
    [Fact]
    public async Task Steps_on_real_loopback_sockets_a_silent_listener_a_closing_one_and_a_closed_port()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0); silent.Start(); int silentPort = ((IPEndPoint)silent.LocalEndpoint).Port;
        var accept = Task.Run(async () => { var held = new List<TcpClient>(); try { while (true) held.Add(await silent.AcceptTcpClientAsync()); } catch (Exception) { foreach (var c in held) c.Dispose(); } });
        Assert.Equal(PathOutcome.Ok, (await PathTestSteps.DnsAsync("localhost", default)).Outcome);
        Assert.Equal(PathOutcome.DnsFailed, (await PathTestSteps.DnsAsync("no-such-name.invalid", default)).Outcome);
        Assert.Equal(PathOutcome.Ok, (await PathTestSteps.TcpAsync("127.0.0.1", silentPort, default)).Outcome);
        var tls = await PathTestSteps.PlatformTlsAsync("127.0.0.1", silentPort, default, TimeSpan.FromSeconds(1.5));
        Assert.Equal(PathOutcome.Silent, tls.Outcome); Assert.False(tls.Outcome.Answered());
        silent.Stop(); await accept;
        Assert.Equal(PathOutcome.Refused, (await PathTestSteps.TcpAsync("127.0.0.1", silentPort, default)).Outcome);

        // a server that accepts and at once closes is a cut, not «silent» and not «answered»
        using var closing = new TcpListener(IPAddress.Loopback, 0); closing.Start(); int closingPort = ((IPEndPoint)closing.LocalEndpoint).Port;
        var closer = Task.Run(async () => { while (true) { using var c = await closing.AcceptTcpClientAsync(); c.Client.LingerState = new LingerOption(true, 0); } });
        var cut = await PathTestSteps.PlatformTlsAsync("127.0.0.1", closingPort, default, TimeSpan.FromSeconds(3)); closing.Stop();
        Assert.Contains(cut.Outcome, new[] { PathOutcome.Reset, PathOutcome.Closed }); Assert.False(cut.Outcome.Answered());
        try { await closer; } catch (Exception) { }
    }

    // ---- the real client step ----
    [Fact]
    public async Task The_real_client_step_without_the_binary_is_not_run()
    {
        using var job = new JobObject(); var probe = new NaiveClientProbe(Path.Combine(Path.GetTempPath(), "no-such-naive.exe"), job);
        var attempt = await probe.AttemptAsync(new PathTarget("x", "x.example", 443, Kind: "naive"), default);
        Assert.Equal(PathOutcome.NotRun, attempt.Outcome); Assert.Equal("client_binary_missing", attempt.Detail);
    }

    /// The host of a REAL naive server for the live tests: `KVN_PATHTEST_NAIVE_HOST` (`host[:port]`; only a public server name, the test sends DUMMY credentials, so no key is needed) or the host inside the real test key file.
    static (string Host, int Port, string[] Secrets)? RealNaiveHost()
    {
        if (Environment.GetEnvironmentVariable("KVN_PATHTEST_NAIVE_HOST") is { Length: > 0 } e) { var parts = e.Split(':'); return (parts[0], parts.Length > 1 ? int.Parse(parts[1]) : 443, Array.Empty<string>()); }
        if (RealCoreTests.NaiveKeyFile is { } f) { var key = NaiveKey.Parse(File.ReadAllText(f).Trim()); return (key.Host, key.Port, new[] { key.Secret, key.ClientId }); }
        return null;
    }
    public sealed class RealNaiveHostFactAttribute : FactAttribute
    {
        public RealNaiveHostFactAttribute() { if (!File.Exists(Path.Combine(RealCoreFactAttribute.CoreDir, "naive.exe"))) Skip = "no real core bundle here"; else if (RealNaiveHost() is null) Skip = "UNPROVEN: no real naive host (KVN_PATHTEST_NAIVE_HOST) and no real test key here"; }
    }

    /// The REAL stock naive.exe, the REAL config builder, DUMMY credentials, a REAL naive server: the server answers the made-up login, so the tunnel with the client's own look is up. No config is left on disk, no secret in the attempt.
    [RealNaiveHostFact]
    public async Task The_real_naive_client_with_dummy_credentials_gets_an_answer_from_a_real_naive_server_and_leaves_nothing_on_disk()
    {
        var (host, port, secrets) = RealNaiveHost()!.Value; var dir = Path.Combine(Path.GetTempPath(), "kvn-pt-" + Guid.NewGuid().ToString("N")[..8]);
        using var job = new JobObject(); var probe = new NaiveClientProbe(Path.Combine(RealCoreFactAttribute.CoreDir, "naive.exe"), job, runtimeDirectory: dir);
        // a live server on the internet: one silent moment of IT (no answer within the probe's deadline) is not a defect of the client, so up to three attempts, a pause between; one real answer is required
        var tries = new List<string>(); var attempt = await probe.AttemptAsync(new PathTarget("r1", host, port, Kind: "naive"), default);
        for (int i = 1; i < 3 && !attempt.Outcome.Answered(); i++) { tries.Add($"{attempt.Outcome.Ident()} {attempt.Detail}"); await Task.Delay(TimeSpan.FromSeconds(5)); attempt = await probe.AttemptAsync(new PathTarget("r1", host, port, Kind: "naive"), default); }
        Assert.True(attempt.Outcome.Answered(), $"{attempt.Outcome.Ident()} {attempt.Detail} (earlier tries: {string.Join(" | ", tries)})");
        foreach (var secret in secrets) Assert.DoesNotContain(secret, attempt.Detail);
        Assert.Empty(Directory.Exists(dir) ? Directory.GetFiles(dir) : Array.Empty<string>()); try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    /// The service end to end on the REAL key's server: the log is written, masked, has no credentials, and rides inside the diagnostics archive.
    [RealNaiveHostFact]
    public async Task The_service_writes_one_masked_log_and_it_rides_in_the_diagnostics_archive()
    {
        var (host, port, secrets) = RealNaiveHost()!.Value; var dir = Path.Combine(Path.GetTempPath(), "kvn-pt-" + Guid.NewGuid().ToString("N")[..8]);
        using var job = new JobObject(); var gate = new ProbeGate();
        var service = new PathTestService(dir, Path.Combine(RealCoreFactAttribute.CoreDir, "naive.exe"), "0.9.0-test", gate, job, () => false, () => "ethernet", () => TimeSpan.Zero, (_, _) => Task.CompletedTask);
        var progress = new List<(int, int)>();
        var result = await service.RunAsync(new[] { Stored("real", "naive", host, port) }, "real", includeHostNames: false, allServers: false, (d, t) => progress.Add((d, t)), default);
        Assert.False(result.Cancelled); Assert.Equal(1, result.Servers); Assert.Equal((2, 2), progress.Last());
        Assert.DoesNotContain(host, result.Text); foreach (var secret in secrets) Assert.DoesNotContain(secret, result.Text);
        Assert.Contains("real_client", result.Text); Assert.Contains("verdict=ok", result.Text);
        var zip = Path.Combine(dir, "a.zip"); var export = new DiagnosticsExport(LogRedactor.Shared);
        export.Write(zip, new System.Text.Json.Nodes.JsonObject(), Array.Empty<(string, string)>(), Array.Empty<string>(), null, null, "0.9.0-test"); export.AppendFiles(zip, service.LastEntries());
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip); Assert.Contains(archive.Entries, e => e.FullName == "path-test/last.txt"); Assert.Contains(archive.Entries, e => e.FullName == "path-test/last.jsonl");
        Assert.Empty(Directory.GetFiles(Path.Combine(dir, "run"))); try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
