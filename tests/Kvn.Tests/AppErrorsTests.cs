using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// App errors against the REAL `xray_fluent.client_reports.app_errors` (tools/golden_app_errors.py): the codes and frames, validity, the record text of the batch body, the store file through a scripted day (adds, the daily limit, a repeat while one is on its
/// way, a week later, eviction), and a store file read back from damaged texts. The transport classes are checked on REAL failures of this machine: a name that does not exist, a closed port, a silent listener, a plain-HTTP port spoken to in TLS.
[Collection("AppErrors sink")]   // one sink for the whole process: side by side one class took it from the other (gate of 1.0.29, 2026-12-27)
public class AppErrorsTests
{
    static readonly JsonNode G = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "app_errors.golden.json")))!;
    const long T0 = 1_800_000_000_000;

    static string? S(JsonNode? n) => n is null ? null : n.ToString();
    static AppError DecodeError(JsonNode j) => new(S(j["step"])!, S(j["code"])!, ((JsonArray)j["frames"]!).Select(x => x!.ToString()).ToList(), j["sub"] is JsonObject s ? new SubscriptionFact((bool)s["ours"]!, S(s["route"])!) : null);
    static AttemptDetails DecodeDetails(JsonNode d)
    {
        ReportSettings? settings = d["settings"] is JsonObject so ? new ReportSettings(S(so["mode"]), S(so["dns"]), S(so["masking"]), so["quic_blocked"]?.GetValue<bool>(), so["ipv6"]?.GetValue<bool>(), so["warp_entry"]?.GetValue<bool>()) : null;
        int? Int(JsonNode? n) => n is null ? null : (int)n.GetValue<long>();
        return new AttemptDetails(S(d["server_ip"]), Int(d["port"]), S(d["transport"]), S(d["security"]), S(d["network_type"]), settings, ((JsonArray)d["versions"]!).Select(v => (v![0]!.ToString(), v[1]!.ToString())).ToList(), Int(d["warp_retries"]));
    }
    static AppErrorRecord DecodeRecord(JsonNode j) => new(S(j["report_id"])!, DecodeError(j["error"]!), (int)j["count"]!, (long)j["occurred_at_ms"]!, S(j["app_version"])!, S(j["network_token"])!, DecodeDetails(j["details"]!));
    /// The ids are random: in a text they are named by the order they first appear in.
    static string Normalize(string? text) { if (text is null) return ""; var ids = new List<string>(); return Regex.Replace(text, "\"(?:id|report_id)\":\"([0-9a-f]{32})\"", m => { var id = m.Groups[1].Value; int at = ids.IndexOf(id); if (at < 0) { ids.Add(id); at = ids.Count - 1; } return m.Value.Replace(id, "ID" + at); }); }
    static string RecordText(AppErrorRecord r) => PyJson.Dumps(JsonNode.Parse(PyJson.Dumps(AppErrors.RecordJson("0123456789abcdef0123456789abcdef", "zapret-kvn", "windows", r, "direct", 90_000), false)), false);

    [Fact]
    public void Codes_frames_modules_validity_and_the_record_text_equal_Python()
    {
        foreach (var c in (JsonArray)G["codes"]!) Assert.Equal(S(c![2]), AppErrors.Code(S(c[0])!, S(c[1])));
        foreach (var f in (JsonArray)G["frames"]!) Assert.True(S(f![2]) == AppErrors.Frame(S(f[0]), f[1] is null ? null : (int)f[1]!), $"frame {S(f[0])}:{f[1]}");
        foreach (var m in (JsonArray)G["modules"]!) Assert.Equal(S(m![1]), AppErrors.ModuleOf(S(m[0])));
        foreach (var v in (JsonArray)G["valid"]!) Assert.True((bool)v!["valid"]! == AppErrors.IsValid(DecodeError(v["error"]!)), "valid " + v["error"]);
        foreach (var r in (JsonArray)G["record_json"]!) Assert.Equal(S(r!["json"]), RecordText(DecodeRecord(r["rec"]!)));
        foreach (var s in (JsonArray)G["sub_status"]!) { var e = AppErrors.SubscriptionErrorOf(s![0] is null ? null : (int)s[0]!, null, true, "direct")!; Assert.Equal(S(s[1]), e.Code); Assert.Equal(S(s[2]), AppErrors.SubscriptionErrorOf(s[0] is null ? null : (int)s[0]!, null, false, "weird")!.Subscription!.Route); }
        foreach (var s in (JsonArray)G["starts"]!) Assert.Equal(S(s![1]), AppErrors.StartErrorOf(s[0] is null ? null : new Exception(S(s[0])!)).Code);
    }

    [Fact]
    public void The_store_file_the_daily_limit_the_repeat_counting_and_the_eviction_equal_Python()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-apperr-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); var path = Path.Combine(dir, "app-errors.json"); long clock = T0;
        try
        {
            var store = new AppErrors.Store(path, () => clock); var steps = ((JsonArray)G["store"]!).ToList(); string File_() => File.Exists(path) ? File.ReadAllText(path) : "";
            AppErrorRecord? last = null; List<AppErrorRecord> due = new(); int i = 0; var errors = new Dictionary<string, AppError>();
            string Where() => $"step {i}: {steps[i]!["op"] ?? steps[i]!["label"]}";
            void Snap(JsonNode s) { Assert.Equal(Normalize(S(s["file"])), Normalize(File.Exists(path) ? File_() : null)); Assert.Equal((int)s["size"]!, store.Size()); }
            // the first part follows the recorded operations one by one
            for (; i < steps.Count; i++)
            {
                var s = steps[i]!;
                if (s["op"]?.ToString() == "add")
                {
                    var a = (JsonArray)s["args"]!; if (i == 1) { } var error = DecodeError(a[0]!); long? at = a[4] is null ? null : (long)a[4]!; if (a[4] is not null) clock += 1000;
                    last = store.Add(error, S(a[1])!, S(a[2])!, a[3] is null ? new AttemptDetails() : DecodeDetails(a[3]!), at);
                    if (s["ret"] is null) Assert.Null(last); else { Assert.NotNull(last); Assert.Equal(Normalize(PyJson.Dumps(s["ret"], false)).Replace("\"report_id\":\"ID0\"", ""), Normalize(PyJson.Dumps(RecordAsJson(last!), false)).Replace("\"report_id\":\"ID0\"", "")); }
                }
                else if (s["op"]?.ToString() == "due") { due = store.Due((int)s["limit"]!); var want = ((JsonArray)s["ret"]!).Select(x => Normalize(PyJson.Dumps(WithoutId(x!), false))).ToList(); Assert.Equal(want, due.Select(x => Normalize(PyJson.Dumps(WithoutId(RecordAsJson(x)), false))).ToList()); if (i + 1 < steps.Count && steps[i + 1]!["op"]?.ToString() == "sent") { } }
                else if (s["op"]?.ToString() == "sent") { clock += 5000; store.Sent(due.Take(1).ToList()); }
                else if (s["label"] is not null) { if (S(s["label"]) == "repeat while on its way") break; if (S(s["label"]) == "after due") { } Snap(s); }
            }
            // the rest is scripted the same way as the recorder did it
            var e2 = DecodeError(((JsonArray)steps.First(x => x!["op"]?.ToString() == "add" && x["args"]![0]!["code"]!.ToString() == "start:CORE_X")!["args"]!)[0]!);
            var mid = store.Add(e2, "0.9.0.3", "", new AttemptDetails())!; clock += 10; store.Add(e2, "0.9.0.3", "", new AttemptDetails()); store.Sent(new[] { mid }); Snap(steps[i]!);
            clock += AppErrors.SendEveryMs + 1; due = store.Due(10); i++; Assert.Equal(((JsonArray)steps[i]!["ret"]!).Count, due.Count); i++; Snap(steps[i]!);
            clock += 8L * 24 * 3600 * 1000; due = store.Due(10); i++; Assert.Equal(((JsonArray)steps[i]!["ret"]!).Count, due.Count); i++; Snap(steps[i]!);
            for (int k = 0; k < 40; k++) store.Add(new AppError("crash", $"crash:Kind{k}", Array.Empty<string>()), "0.9.0.3", "", new AttemptDetails()); i++; Snap(steps[i]!); Assert.Equal(AppErrors.MaxPending, store.Size());
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    static JsonNode RecordAsJson(AppErrorRecord r) => JsonNode.Parse(PyJson.Dumps(new JsonObject
    {
        ["report_id"] = r.ReportId, ["error"] = new JsonObject { ["step"] = r.Error.Step, ["code"] = r.Error.Code, ["frames"] = new JsonArray(r.Error.FramesOrEmpty.Select(f => (JsonNode)f).ToArray()), ["sub"] = r.Error.Subscription is null ? null : new JsonObject { ["ours"] = r.Error.Subscription.Ours, ["route"] = r.Error.Subscription.Route } },
        ["count"] = r.Count, ["occurred_at_ms"] = r.OccurredAtMs, ["app_version"] = r.AppVersion, ["network_token"] = r.NetworkToken, ["details"] = DetailsAsJson(r.DetailsOrEmpty),
    }, false))!;
    static JsonNode DetailsAsJson(AttemptDetails d) => new JsonObject
    {
        ["server_ip"] = d.ServerIp, ["port"] = d.Port, ["transport"] = d.Transport, ["security"] = d.Security, ["network_type"] = d.NetworkType,
        ["settings"] = d.Settings is null ? null : new JsonObject { ["mode"] = d.Settings.Mode, ["dns"] = d.Settings.Dns, ["masking"] = d.Settings.Masking, ["quic_blocked"] = d.Settings.QuicBlocked, ["ipv6"] = d.Settings.Ipv6, ["warp_entry"] = d.Settings.WarpEntry },
        ["versions"] = new JsonArray((d.Versions ?? Array.Empty<(string, string)>()).Select(v => (JsonNode)new JsonArray(v.Item1, v.Item2)).ToArray()), ["warp_retries"] = d.WarpRetries,
    };
    static JsonNode WithoutId(JsonNode n) { var o = (JsonObject)JsonNode.Parse(n.ToJsonString())!; o.Remove("report_id"); return o; }

    [Fact]
    public void Damaged_store_files_are_read_back_like_Python()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-apperr-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
        try
        {
            foreach (var r in (JsonArray)G["reads"]!)
            {
                var path = Path.Combine(dir, "r.json"); File.WriteAllText(path, S(r!["text"])!); var store = new AppErrors.Store(path, () => 5);
                var due = store.Due(100); var want = ((JsonArray)r["pending"]!).ToList();   // `due` with now=5 keeps what is fresh and sendable: here everything that was read
                Assert.True(want.Count == store.Size(), $"file «{S(r["text"])![..Math.Min(40, S(r["text"])!.Length)]}»: {store.Size()} records, Python {want.Count}");
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Real_failures_of_this_machine_get_the_transport_class_the_report_names()
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(3) }) { Timeout = TimeSpan.FromSeconds(4) };
        async Task<string> Class(Func<Task> work) { try { await work(); return "none"; } catch (Exception e) { return AppErrors.TransportOf(e); } }
        Assert.Equal("dns", await Class(() => http.GetAsync("http://this-name-does-not-exist.invalid/")));
        var closed = new TcpListener(IPAddress.Loopback, 0); closed.Start(); int port = ((IPEndPoint)closed.LocalEndpoint).Port; closed.Stop();
        // Windows itself knocks three times on a closed port (about 2 s) before it says «refused»: a loaded PC ran out of the 3 s above (gate of 1.0.17), so this check waits longer. It asks for the class, not for the speed
        using var patient = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = TimeSpan.FromSeconds(25) };
        Assert.Equal("refused", await Class(() => patient.GetAsync($"http://127.0.0.1:{port}/")));
        var silent = new TcpListener(IPAddress.Loopback, 0); silent.Start(); try { Assert.Equal("timeout", await Class(() => http.GetAsync($"http://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}/"))); } finally { silent.Stop(); }
        var plain = new TcpListener(IPAddress.Loopback, 0); plain.Start(); var serve = Task.Run(async () => { using var c = await plain.AcceptTcpClientAsync(); using var s = c.GetStream(); var buf = new byte[4096]; await s.ReadAsync(buf); await s.WriteAsync("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n"u8.ToArray()); });
        try { Assert.Equal("tls", await Class(() => http.GetAsync($"https://127.0.0.1:{((IPEndPoint)plain.LocalEndpoint).Port}/"))); } finally { plain.Stop(); }
    }

    /// 8-10 reports per session of the owner's PC said only `crash:AggregateException` with no frames: a task nobody awaited failed, and the wrapper has no stack of its own. The report must name what failed inside it.
    [Fact]
    public void A_forgotten_task_that_failed_is_reported_by_the_exception_inside_it_with_its_frames()
    {
        Exception inner; try { Throw(); inner = null!; } catch (Exception e) { inner = e; }
        var wrapped = new AggregateException(new AggregateException(inner));   // a task of a task: the wrapper twice
        var crash = AppErrors.CrashOf(wrapped)!; Assert.Equal("crash:InvalidOperationException", crash.Code); Assert.Contains(crash.FramesOrEmpty, f => f.Contains(nameof(Throw)));
        Assert.Same(inner, AppErrors.Innermost(wrapped)); Assert.Same(inner, AppErrors.Innermost(inner));   // a plain exception stays itself
        var empty = new AggregateException(); Assert.Same(empty, AppErrors.Innermost(empty));              // nothing inside: nothing to unwrap
    }

    [Fact]
    public void A_crash_gets_a_code_and_only_the_frames_of_this_app_and_the_sink_keeps_the_early_ones()
    {
        Exception thrown; try { Throw(); thrown = null!; } catch (Exception e) { thrown = e; }
        var crash = AppErrors.CrashOf(thrown)!; Assert.Equal("crash:InvalidOperationException", crash.Code); Assert.True(AppErrors.IsValid(crash)); Assert.NotEmpty(crash.FramesOrEmpty); Assert.Contains(crash.FramesOrEmpty, f => f.Contains(nameof(Throw)));   // (a long frame keeps its tail, like in Python)
        Assert.DoesNotContain(crash.FramesOrEmpty, f => f.Contains(@"C:\") || f.Contains("privacy"));   // never a path
        var seen = new List<string>(); AppErrors.SetSink(null); for (int i = 0; i < 10; i++) AppErrors.Note(new AppError("update", $"update:e{i}")); AppErrors.SetSink(e => seen.Add(e.Code));
        Assert.Equal(8, seen.Count); AppErrors.Note(new AppError("update", "update:later")); Assert.Equal("update:later", seen[^1]); AppErrors.SetSink(null);
    }
    static void Throw() => throw new InvalidOperationException("secret C:\\Users\\privacy\\x message that must never be sent");
}
