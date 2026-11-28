using System.Text.Json.Nodes;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// Parity with Python (tools/golden_smart.py): the smart check driven through scripted and random timelines. After every operation the log lines, the statuses, the selection calls, the workers it started and its whole state equal
/// what the real Python module recorded.
public class SmartSwitchTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "smart.golden.json")))!;

    sealed class Worker(string kind, int index, JsonNode? arg) { public string Kind { get; } = kind; public int Index { get; } = index; public JsonNode? Arg { get; } = arg; public bool Cancelled; }

    sealed class Host : ISmartHost
    {
        public List<SmartNode> All = new(); public int NodeCount; public bool AutoSwitch = true, Reconnect = true, LowSpeed = true, ConnectedNow = true, SwitchingNow, ReconnectingNow, Transition, Speed, Busy, Tun; public double Warmup; public string? Selected; public int Port = 10809;
        public IReadOnlySet<string>? Available; public readonly List<Worker> Workers = new(); public readonly List<string> Logs = new(), Selects = new(); public readonly List<string[]> Statuses = new(); public readonly ProbeGate Gate = new(); public double Now;
        public bool AutoSwitchEnabled => AutoSwitch; public bool AutoReconnectEnabled => Reconnect; public bool LowSpeedEnabled => LowSpeed; public bool Connected => ConnectedNow; public bool Switching => SwitchingNow; public bool Reconnecting => ReconnectingNow;
        public bool TransitionInProgress => Transition; public double WarmupUntil => Warmup; public bool SpeedTestRunning => Speed; public bool PingBusy => Busy; public IReadOnlyList<SmartNode> Nodes => All.Take(NodeCount).ToList(); public string? SelectedId => Selected; public SmartNode? SelectedNode => All.FirstOrDefault(n => n.Id == Selected);
        public int HttpPort => Port; public bool TunMode => Tun; public IReadOnlySet<string>? AvailableIds => Available;
        public object StartCurrentProbe(int? httpPort) { var w = new Worker("current", Workers.Count, httpPort is null ? null : JsonValue.Create(httpPort)); Workers.Add(w); return w; }
        public object StartCandidateProbe(IReadOnlyList<SmartNode> nodes) { var w = new Worker("candidates", Workers.Count, new JsonArray(nodes.Select(n => (JsonNode?)n.Id).ToArray())); Workers.Add(w); return w; }
        public void CancelWorker(object worker) => ((Worker)worker).Cancelled = true;
        public bool TryCandidate(string server) => Gate.TryCandidate(server, Now);
        public void Log(string text) => Logs.Add(text); public void Status(string level, string text) => Statuses.Add(new[] { level, text }); public void Select(string nodeId) { Selects.Add(nodeId); Selected = nodeId; } public void MarkLastSwitch(double now) { }
    }

    static List<string> Strings(JsonNode? n) => ((JsonArray?)n)?.Select(x => x!.ToString()).ToList() ?? new();
    static void Near(double want, double got, string what) => Assert.True(Math.Abs(want - got) < 1e-6, $"{what}: Python {want}, C# {got}");

    static void CompareState(JsonObject want, SmartSwitchState s, string where)
    {
        Assert.True(want["phase"]!.ToString() == s.Phase, $"{where}: phase {want["phase"]} vs {s.Phase}");
        Near(want["low_since"]!.GetValue<double>(), s.LowSince, where + " low_since"); Assert.Equal(want["observed"]?.ToString(), s.ObservedNodeId); Near(want["cooldown"]!.GetValue<double>(), s.CooldownUntil, where + " cooldown"); Near(want["hold"]!.GetValue<double>(), s.HoldUntil, where + " hold");
        Assert.Equal(want["node"]?.ToString(), s.NodeId); Near(want["current_bps"]!.GetValue<double>(), s.CurrentBps, where + " current_bps"); Assert.Equal(Strings(want["candidates"]), s.CandidateIds);
        var results = (JsonObject)want["results"]!; Assert.Equal(results.Count, s.Results.Count); foreach (var kv in results) { Assert.True(s.Results.ContainsKey(kv.Key), where + " result " + kv.Key); if (kv.Value is null) Assert.Null(s.Results[kv.Key]); else Near(kv.Value.GetValue<double>(), s.Results[kv.Key]!.Value, where + " result"); }
        var slow = (JsonObject)want["slow_until"]!; Assert.Equal(slow.Count, s.SlowUntil.Count); foreach (var kv in slow) Near(kv.Value!.GetValue<double>(), s.SlowUntil[kv.Key], where + " slow_until");
        var times = ((JsonArray)want["switch_times"]!).Select(x => x!.GetValue<double>()).ToList(); Assert.Equal(times.Count, s.SwitchTimes.Count); for (int i = 0; i < times.Count; i++) Near(times[i], s.SwitchTimes[i], where + " switch_times");
        var alarms = (JsonObject)want["false_alarms"]!; Assert.Equal(alarms.Count, s.FalseAlarms.Count); foreach (var kv in alarms) Assert.Equal(kv.Value!.GetValue<int>(), s.FalseAlarms[kv.Key]);
        Assert.Equal(want["reason"]!.ToString(), s.Reason); Assert.Equal(Strings(want["dead_clusters"]), s.DeadClusters); Near(want["window_bytes"]!.GetValue<double>(), s.WindowBytes, where + " window_bytes"); Assert.Equal(want["generation"]!.GetValue<int>(), s.Generation);
        Near(want["dead_notice"]!.GetValue<double>(), s.DeadNoticeAt, where + " dead_notice"); Assert.Equal(want["suspicion"]!.ToString(), s.Suspicion);
    }

    [Fact]
    public void Every_scripted_and_random_timeline_equals_the_real_Python_module_operation_by_operation()
    {
        var rows = ((JsonArray)Golden["nodes"]!).Cast<JsonObject>().Select(r => new SmartNode(r["id"]!.ToString(), r["name"]!.ToString(), r["server"]!.ToString(), r["speed"]?.GetValue<double>(), r["ping"]?.GetValue<int>(), r["alive"]?.GetValue<bool>(), r["order"]!.GetValue<int>(), r["maintenance"]!.GetValue<bool>(), r["measurable"]!.GetValue<bool>())).ToList();
        int ops = 0, switches = 0, logs = 0; var shapes = new HashSet<string>();
        foreach (var run in ((JsonArray)Golden["runs"]!).Cast<JsonObject>())
        {
            var name = run["name"]!.ToString(); var host = new Host { All = rows, NodeCount = rows.Count, Selected = rows[0].Id }; var smart = new SmartSwitch(host); JsonObject? last = null;
            var played = ((JsonArray)run["ops"]!).Cast<JsonObject>().ToList(); var timeline = ((JsonArray)run["timeline"]!).Cast<JsonObject>().ToList(); Assert.Equal(played.Count, timeline.Count);
            for (int i = 0; i < played.Count; i++)
            {
                var op = played[i]; var where = $"{name} #{i} {op["op"]}"; if (op["now"] is { } nowNode) host.Now = nowNode.GetValue<double>(); int l0 = host.Logs.Count, s0 = host.Statuses.Count, c0 = host.Selects.Count, w0 = host.Workers.Count;
                Worker? W() => op["worker"] is null ? null : host.Workers[op["worker"]!.GetValue<int>()];
                switch (op["op"]!.ToString())
                {
                    case "check":
                    {
                        (int, double, int)? demand = op["demand"] is JsonObject d ? (d["active"]!.GetValue<int>(), d["down_bps"]!.GetValue<double>(), d["growing"]!.GetValue<int>()) : null;
                        smart.Check(op["down"]!.GetValue<double>(), op["now"]!.GetValue<double>(), op["valid"]!.GetValue<bool>(), demand, op["dead"] is JsonArray dead ? Strings(dead) : null); break;
                    }
                    case "probe": smart.OnCurrentProbeMeasured(W(), op["bps"]?.GetValue<double>(), op["now"]!.GetValue<double>()); break;
                    case "result": smart.OnCandidateResult(W(), op["id"]!.ToString(), op["mbps"]?.GetValue<double>()); break;
                    case "done": smart.OnCandidatesDone(W(), op["now"]!.GetValue<double>()); break;
                    case "cancel": smart.Cancel(op["reason"]!.ToString()); break;
                    case "manual": smart.NoteManualSelection(op["now"]!.GetValue<double>()); break;
                    case "set":
                        foreach (var kv in (JsonObject)op["attrs"]!)
                            switch (kv.Key)
                            {
                                case "settings.auto_switch_enabled": host.AutoSwitch = kv.Value!.GetValue<bool>(); break;
                                case "settings.auto_reconnect_enabled": host.Reconnect = kv.Value!.GetValue<bool>(); break;
                                case "settings.auto_switch_low_speed_enabled": host.LowSpeed = kv.Value!.GetValue<bool>(); break;
                                case "connected": host.ConnectedNow = kv.Value!.GetValue<bool>(); break;
                                case "_switching": host.SwitchingNow = kv.Value!.GetValue<bool>(); break;
                                case "_reconnecting": host.ReconnectingNow = kv.Value!.GetValue<bool>(); break;
                                case "transition": host.Transition = kv.Value!.GetValue<bool>(); break;
                                case "busy": host.Busy = kv.Value!.GetValue<bool>(); break;
                                case "speed_running": host.Speed = kv.Value!.GetValue<bool>(); break;
                                case "selected": host.Selected = kv.Value!.ToString(); break;
                                case "available": host.Available = kv.Value is null ? null : Strings(kv.Value).ToHashSet(); break;
                                case "nodes_count": host.NodeCount = kv.Value!.GetValue<int>(); break;
                                case "http_port": host.Port = kv.Value!.GetValue<int>(); break;
                                case "tun_mode": host.Tun = kv.Value!.GetValue<bool>(); break;
                                case "_auto_switch_warmup_until": host.Warmup = kv.Value!.GetValue<double>(); break;
                                case "_smart_switch_manual_at": smart.ManualAt = kv.Value!.GetValue<double>(); break;
                                default: throw new InvalidOperationException("unknown attribute " + kv.Key);
                            }
                        break;
                    default: throw new InvalidOperationException(op["op"]!.ToString());
                }
                var want = timeline[i];
                { var wl = Strings(want["logs"]); var gl = host.Logs.Skip(l0).ToList(); Assert.True(wl.SequenceEqual(gl), $"{where} (now={host.Now}):\nPython: {string.Join(" // ", wl.Select(x => x[..Math.Min(90, x.Length)]))}\nC#:     {string.Join(" // ", gl.Select(x => x[..Math.Min(90, x.Length)]))}\nop: {op.ToJsonString()[..Math.Min(200, op.ToJsonString().Length)]}"); }
                var wantStatuses = ((JsonArray?)want["statuses"])?.Select(x => Strings(x)).ToList() ?? new(); var gotStatuses = host.Statuses.Skip(s0).Select(x => x.ToList()).ToList(); Assert.Equal(wantStatuses.Count, gotStatuses.Count); for (int k = 0; k < wantStatuses.Count; k++) Assert.Equal(wantStatuses[k], gotStatuses[k]);
                Assert.Equal(Strings(want["selected"]), host.Selects.Skip(c0).ToList());
                var wantWorkers = ((JsonArray?)want["workers"])?.Cast<JsonArray>().ToList() ?? new(); Assert.Equal(wantWorkers.Count, host.Workers.Count - w0);
                for (int k = 0; k < wantWorkers.Count; k++) { var w = host.Workers[w0 + k]; Assert.Equal(wantWorkers[k][0]!.ToString(), w.Kind); Assert.Equal(wantWorkers[k][1]!.GetValue<int>(), w.Index); Assert.True(JsonNode.DeepEquals(wantWorkers[k][2], w.Arg), $"{where}: worker argument"); }
                if (want["state"] is JsonObject st) last = st; CompareState(last!, smart.State, where);
                ops++; logs += want["logs"] is JsonArray la ? la.Count : 0; switches += want["selected"] is JsonArray sa ? sa.Count : 0; if (want["logs"] is JsonArray lg) foreach (var line in lg) shapes.Add(line!.ToString().Split(':')[0][..Math.Min(40, line.ToString().Split(':')[0].Length)]);
            }
        }
        Assert.True(ops > 9000 && logs > 500 && switches >= 5 && shapes.Count >= 15, $"{ops} ops, {logs} log lines, {switches} switches, {shapes.Count} line shapes: the corpus must walk the flow");
    }

    [Fact]
    public void The_pure_policy_equals_Python_decision_and_ripening_of_the_suspicion()
    {
        foreach (var d in ((JsonArray)Golden["decisions"]!).Cast<JsonObject>())
        {
            var results = ((JsonObject)d["results"]!).ToDictionary(kv => kv.Key, kv => kv.Value?.GetValue<double>()); var got = SmartSwitch.Decide(d["current"]!.GetValue<double>(), results);
            if (d["decision"] is JsonArray want) { Assert.NotNull(got); Assert.Equal(want[0]!.ToString(), got!.Value.NodeId); Near(want[1]!.GetValue<double>(), got.Value.Bps, "decision"); } else Assert.Null(got);
        }
        foreach (var p in ((JsonArray)Golden["policy"]!).Cast<JsonObject>())
        {
            var st = new SmartSwitchState(); (int, double, int)? demand = p["demand"] is JsonObject d ? (d["active"]!.GetValue<int>(), d["down_bps"]!.GetValue<double>(), d["growing"]!.GetValue<int>()) : null;
            var ripe = Enumerable.Range(0, 40).Select(t => SmartSwitch.Observe(st, t * 2.0, 1000.0, true, demand)).ToList(); Assert.Equal(((JsonArray)p["ripe"]!).Select(x => x!.GetValue<bool>()), ripe); Near(p["low_since"]!.GetValue<double>(), st.LowSince, "low_since"); Near(p["window"]!.GetValue<double>(), st.WindowBytes, "window");
        }
        Assert.Contains(((JsonArray)Golden["policy"]!).Cast<JsonObject>(), p => ((JsonArray)p["ripe"]!).Any(x => x!.GetValue<bool>()));
    }
}
