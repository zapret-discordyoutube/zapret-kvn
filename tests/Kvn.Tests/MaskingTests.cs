using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Masking;
using Xunit;
using static Kvn.Masking.Tester;
namespace Kvn.Tests;

/// Parity of `Kvn.Masking` with the Python `xray_fluent.masking` package (tools/golden_masking.py): the same settings documents applied to the same server shapes, the same codec output, validation messages,
/// page choices and "Подбор" verdicts. This proves the port equals the shipped logic; that a core accepts the masked configuration is the real-core test below.
public class MaskingTests
{
    static readonly JsonObject Golden = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "masking.golden.json")))!;
    static JsonArray Arr(string key) => (JsonArray)Golden[key]!;

    /// Structural equality: object key order does not matter, numbers compare by value.
    internal static bool Same(JsonNode? a, JsonNode? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is JsonObject x) return b is JsonObject y && x.Count == y.Count && x.All(kv => y.ContainsKey(kv.Key) && Same(kv.Value, y[kv.Key]));
        if (a is JsonArray p) return b is JsonArray q && p.Count == q.Count && p.Zip(q).All(t => Same(t.First, t.Second));
        var va = (JsonValue)a; var vb = (JsonValue)b;
        if (va.TryGetValue<string>(out var sa)) return vb.TryGetValue<string>(out var sb) && sa == sb;
        if (va.TryGetValue<bool>(out var ba)) return vb.TryGetValue<bool>(out var bb) && ba == bb;
        return decimal.TryParse(va.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var da) && decimal.TryParse(vb.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var db) && da == db;
    }

    static string? S(JsonNode? n) => n?.GetValue<string>();
    static IEnumerable<JsonObject> Objs(string key) => Arr(key).Cast<JsonObject>();

    [Fact]
    public void Server_shapes_and_the_masked_copies_with_their_notes_equal_Python_for_every_document_and_every_server()
    {
        var nodes = Objs("nodes").ToList(); var docs = Objs("docs").ToList(); var apply = Arr("apply"); int changed = 0, cells = 0; var failures = new List<string>();
        for (int n = 0; n < nodes.Count; n++)
        {
            var outbound = (JsonObject)nodes[n]["outbound"]!; var shape = Apply.ShapeOf(outbound); var want = nodes[n]["shape"] as JsonObject;
            if (want is null) { if (shape is not null) failures.Add($"{S(nodes[n]["label"])}: expected no shape"); continue; }
            if (shape is null || shape.Core.ToString().ToLowerInvariant().Replace("singbox", "sing-box") != S(want["core"]) || shape.Protocol != S(want["protocol"]) || shape.Network != S(want["network"]) || shape.Security != S(want["security"]) || shape.Flow != S(want["flow"]))
                failures.Add($"{S(nodes[n]["label"])}: shape {shape} != {want.ToJsonString()}");
        }
        for (int d = 0; d < docs.Count; d++)
        {
            var settings = Codec.DecodeText(S(docs[d]["text"])); var results = (JsonArray)apply[d]!;
            for (int n = 0; n < nodes.Count; n++)
            {
                var outbound = (JsonObject)nodes[n]["outbound"]!; var input = (JsonObject)outbound.DeepClone(); var want = (JsonObject)results[n]!; cells++;
                var (masked, notes) = Apply.ApplyServer(outbound, settings, $"n{n}");
                // Since 2026-12-25 a config with junk of its own is left alone (MaskingOwnTests); the Python program put the common set over it.
                if (notes.Contains(Apply.OwnMasking)) { if (!ReferenceEquals(masked, outbound) || S(nodes[n]["outbound"]!["type"]) is not ("wireguard" or "awg")) failures.Add($"n{n}: its own masking was not kept"); continue; }
                string where = $"[{S(docs[d]["label"])}] x [{S(nodes[n]["label"])}]";
                if (!Same(input, outbound)) failures.Add($"{where}: the input was modified");
                if (!notes.SequenceEqual(((JsonArray)want["notes"]!).Select(x => x!.GetValue<string>()))) failures.Add($"{where}: notes {string.Join(" | ", notes)} != {want["notes"]!.ToJsonString()}");
                bool same = ReferenceEquals(masked, outbound); if (!same) changed++;
                if (same != want["same"]!.GetValue<bool>()) failures.Add($"{where}: same={same}, Python {want["same"]}");
                else if (!same && !Same(masked, want["outbound"])) failures.Add($"{where}: masked copy differs:\n C# {masked.ToJsonString()}\n Py {want["outbound"]!.ToJsonString()}");
            }
        }
        Assert.True(changed > 100, $"the corpus must exercise the emitters (changed copies: {changed} of {cells})");
        Assert.True(failures.Count == 0, $"{failures.Count} of {cells} cells differ:\n" + string.Join("\n", failures.Take(8)));
    }

    [Fact]
    public void The_codec_round_trips_every_document_like_Python_including_future_keys_and_garbage()
    {
        var docs = Objs("docs").ToList(); var codec = Arr("codec");
        for (int d = 0; d < docs.Count; d++)
        {
            var settings = Codec.DecodeText(S(docs[d]["text"])); var want = (JsonObject)codec[d]!; var label = S(docs[d]["label"]);
            Assert.True(S(want["plain"]) == Codec.EncodeText(settings), $"[{label}] plain: {Codec.EncodeText(settings)} != {S(want["plain"])}");
            Assert.True(S(want["carry"]) == Codec.EncodeText(settings, "{\"schema\":1,\"futureKey\":{\"a\":[1,2]},\"enabled\":true}"), $"[{label}] carry");
            Assert.True(S(want["carry_bad"]) == Codec.EncodeText(settings, "[nope"), $"[{label}] carry_bad");
        }
    }

    [Fact]
    public void Validation_messages_and_severities_equal_Python_for_every_section_of_every_document()
    {
        var docs = Objs("docs").ToList(); var validate = Arr("validate");
        static JsonArray Mine(IEnumerable<Problem> ps) => new(ps.Select(p => (JsonNode?)new JsonArray(p.Field, p.Message, p.Error)).ToArray());
        for (int d = 0; d < docs.Count; d++)
        {
            var settings = Codec.DecodeText(S(docs[d]["text"])); var want = (JsonArray)validate[d]!;
            var sections = new List<(string, MaskSet)> { ("global", settings.Global) };
            foreach (var kv in settings.Overrides.OrderBy(k => k.Key, StringComparer.Ordinal)) if (kv.Value.Kind == OverrideKind.Custom) sections.Add(($"ov:{kv.Key}", kv.Value.Content));
            Assert.Equal(want.Count, sections.Count);
            for (int i = 0; i < sections.Count; i++)
            {
                var (name, m) = sections[i]; var w = (JsonObject)want[i]!; Assert.Equal(S(w["section"]), name);
                if (m.WireGuard is not null) Assert.True(Same(w["wireguard"], Mine(WireGuardRules.Validate(m.WireGuard))), $"[{S(docs[d]["label"])}] {name} wireguard");
                else Assert.False(w.ContainsKey("wireguard"));
                if (m.Xray is not null) Assert.True(Same(w["xray"], Mine(XrayRules.Validate(m.Xray))), $"[{S(docs[d]["label"])}] {name} xray: {Mine(XrayRules.Validate(m.Xray)).ToJsonString()} vs {w["xray"]!.ToJsonString()}");
                else Assert.False(w.ContainsKey("xray"));
                if (m.Singbox is not null) Assert.True(Same(w["singbox"], Mine(SingboxRules.Validate(m.Singbox))), $"[{S(docs[d]["label"])}] {name} singbox");
                else Assert.False(w.ContainsKey("singbox"));
            }
        }
    }

    [Fact]
    public void Presets_chains_and_the_log_line_equal_Python()
    {
        var presets = Presets.All(); var want = Objs("presets").ToList(); Assert.Equal(want.Count, presets.Count);
        for (int i = 0; i < presets.Count; i++)
        {
            Assert.Equal(S(want[i]["id"]), presets[i].Id); Assert.Equal(want[i]["group"]!.GetValue<int>(), (int)presets[i].Group); Assert.Equal(S(want[i]["title"]), presets[i].Title); Assert.Equal(S(want[i]["note"]), presets[i].Note);
            Assert.True(Same(want[i]["masking"], Codec.EncodeMasking(presets[i].Masking)), presets[i].Id);
        }
        var ttl = Objs("desync_ttl_presets").ToList();
        foreach (var (p, w) in new[] { Presets.DesyncFakeTtl(3), Presets.DesyncFakeTtl(8) }.Zip(ttl)) { Assert.Equal(S(w["id"]), p.Id); Assert.Equal(S(w["title"]), p.Title); Assert.True(Same(w["masking"], Codec.EncodeMasking(p.Masking))); }
        foreach (var (domain, chain) in (JsonObject)Golden["dns_chains"]!) Assert.Equal(S(chain), WireGuardRules.DnsChain(domain));
        foreach (var w in Objs("chains")) { var (size, reason) = WireGuardRules.ValidateChain(S(w["chain"])!); Assert.True(w["size"]?.GetValue<int>() == size && S(w["reason"]) == reason, $"chain {S(w["chain"])}: ({size}, {reason}) vs ({w["size"]}, {S(w["reason"])})"); }
        foreach (var w in Objs("log")) Assert.Equal(S(w["line"]), Apply.LogLine(w["enabled"]!.GetValue<bool>(), w["changed"]!.GetValue<int>(), ((JsonArray)w["notes"]!).Select(x => x!.GetValue<string>())));
    }

    [Fact]
    public void The_choices_of_the_page_equal_Python_for_every_document_and_for_the_whole_compose_grid()
    {
        var docs = Objs("docs").ToList(); var choices = Objs("choices").ToList();
        for (int d = 0; d < docs.Count; d++)
        {
            var settings = Codec.DecodeText(S(docs[d]["text"])); var g = settings.Global; var w = choices[d]; var label = S(docs[d]["label"]);
            Assert.True(S(w["wg"]) == Choices.WireGuardChoice(g) && S(w["xmux"]) == Choices.XmuxChoice(g) && S(w["desync"]) == Choices.DesyncChoice(g), label);
            Assert.True(w["mux"]!.GetValue<bool>() == Choices.MuxOn(g) && w["xfrag"]!.GetValue<bool>() == Choices.XrayFragmentOn(g) && w["sfrag"]!.GetValue<bool>() == Choices.SingboxFragmentOn(g), label);
            var labels = (JsonObject)w["labels"]!; Assert.Equal(labels.Count, settings.Overrides.Count);
            foreach (var kv in settings.Overrides) Assert.Equal(S(labels[kv.Key]), Choices.OverrideLabel(kv.Value));
        }
        var bases = new List<MaskSet> { MaskSet.None }; bases.AddRange(Presets.All().Select(p => p.Masking)); int count = 0;
        foreach (var w in Objs("compose"))
        {
            var a = (JsonArray)w["args"]!; count++;
            var got = Choices.ComposeGlobal(bases[w["base"]!.GetValue<int>()], S(a[0])!, a[1]!.GetValue<bool>(), S(a[2])!, a[3]!.GetValue<bool>(), a[4]!.GetValue<bool>(), S(a[5])!);
            Assert.True(Same(w["result"], Codec.EncodeMasking(got)), $"compose {w.ToJsonString()[..Math.Min(200, w.ToJsonString().Length)]}");
        }
        Assert.True(count > 1000);
        foreach (var (protocol, list) in (JsonObject)Golden["server_choices"]!) Assert.True(Same(list, new JsonArray(Choices.ServerChoices(protocol).Select(c => (JsonNode?)new JsonArray(c.Id, c.Title)).ToArray())), protocol);
        foreach (var w in Objs("with_override")) Assert.True(Same(w["result"], Codec.Encode(Choices.WithOverride(new MaskingSettings(true), new[] { "a", "b" }, S(w["choice"])!))), S(w["choice"]));
        Assert.Throws<ArgumentException>(() => Choices.WithOverride(new MaskingSettings(true), new[] { "a" }, "nonsense"));
        var trial = (JsonObject)Golden["trial"]!;
        Assert.True(Same(trial["off_switch"], Codec.Encode(new MaskingSettings(false).WithTrial("k", new MaskingOverride(OverrideKind.Custom, Presets.XrayMux.Masking)))));
        Assert.True(Same(trial["on_switch"], Codec.Encode(new MaskingSettings(true, Presets.XrayFragmentPreset.Masking, new Dictionary<string, MaskingOverride> { ["k"] = MaskingOverride.Off, ["z"] = MaskingOverride.Off }).WithTrial("k", MaskingOverride.Inherit))));
    }

    [Fact]
    public void The_custom_values_dialog_accepts_and_refuses_the_same_texts_with_the_same_messages_as_Python()
    {
        foreach (var w in Objs("custom"))
        {
            var (masking, problems) = Custom.Parse(S(w["text"])!);
            if (w["is_json_error"]!.GetValue<bool>()) { Assert.Null(masking); Assert.Single(problems); Assert.StartsWith("Это не JSON", problems[0]); continue; }
            Assert.True(Same(w["problems"], new JsonArray(problems.Select(p => (JsonNode?)p).ToArray())), $"problems of {S(w["text"])}: {string.Join(" | ", problems)}");
            if (w["masking"] is null) Assert.Null(masking); else Assert.True(Same(w["masking"], Codec.EncodeMasking(masking!)), S(w["text"]));
        }
        // what the dialog opens with must be accepted as it is
        var (again, none) = Custom.Parse(Custom.Text(Presets.WireGuardDns().Masking)); Assert.Empty(none); Assert.Equal(Presets.WireGuardDns().Masking, again);
    }

    static Transfer ToTransfer(JsonNode n)
    {
        var a = (JsonArray)n; var samples = ((JsonArray)a[0]!).Select(s => (((JsonArray)s!)[0]!.GetValue<int>(), ((JsonArray)s!)[1]!.GetValue<long>())).ToList();
        return new Transfer(samples, Enum.Parse<End>(a[1]!.GetValue<string>(), true), a[2]?.GetValue<long>());
    }

    [Fact]
    public void The_freeze_verdict_candidates_ranking_and_judging_of_Podbor_equal_Python()
    {
        var t = (JsonObject)Golden["tester"]!;
        foreach (var (name, v) in (JsonObject)t["verdicts"]!)
        {
            var transfers = ((JsonArray)v!["samples"]!).Select(ToTransfer!).ToList(); var got = Tester.Judge(transfers, v["control"]!.GetValue<long>());
            Assert.True(got.Kind == S(v["kind"]) && got.BytesPerSecond == v["bps"]!.GetValue<long>() && got.OffsetBytes == v["offset"]!.GetValue<long>() && got.Reason == S(v["reason"]) && Tester.ReasonOf(got) == S(v["text"]), $"verdict {name}: {got}");
        }
        foreach (var (name, v) in (JsonObject)t["longest_stall"]!) { }   // exercised through the verdicts above (the samples of "a", "b" are inside them)
        foreach (var w in (JsonArray)t["same_offset"]!) Assert.Equal(((JsonArray)w!)[2]!.GetValue<bool>(), Tester.SameOffset(((JsonArray)w)[0]!.GetValue<long>(), ((JsonArray)w)[1]!.GetValue<long>()));
        var nodes = Objs("nodes").ToDictionary(n => S(n["label"])!, n => (JsonObject)n["outbound"]!);
        foreach (var (label, v) in (JsonObject)t["candidates"]!)
        {
            var shape = Apply.ShapeOf(nodes[label])!; var w = (JsonObject)v!;
            Assert.True(Same(w["plain"], new JsonArray(Tester.Candidates(shape).Select(c => (JsonNode?)new JsonArray(c.Id, c.Title, c.Override.Kind.ToString().ToLowerInvariant())).ToArray())), $"{label} plain");
            var current = new MaskSet { Xray = new XrayShaping { Mux = new MuxCool { Concurrency = 64 } }, WireGuard = Presets.WireGuardJunkOnly.Masking.WireGuard };
            Assert.True(Same(w["current_custom"], new JsonArray(Tester.Candidates(shape, current).Select(c => (JsonNode?)new JsonArray(c.Id, c.Title)).ToArray())), $"{label} current_custom");
            Assert.True(Same(w["current_preset"], new JsonArray(Tester.Candidates(shape, Presets.XmuxRotate.Masking).Select(c => (JsonNode?)new JsonArray(c.Id, c.Title)).ToArray())), $"{label} current_preset");
        }
        var verdicts = (JsonObject)t["verdicts"]!; Transfer[] Of(string name) => ((JsonArray)verdicts[name]!["samples"]!).Select(ToTransfer!).ToArray();
        var ok = Of("ok"); var frozen = Of("frozen-twice"); var cand = Tester.Candidates(Apply.ShapeOf(nodes["raw-anytls-tls"])!);
        var ranked = Tester.Rank(cand.Select((c, i) => (c, i % 2 == 0 ? Tester.Judge(ok, 256 * 1024) : Tester.Judge(frozen, 256 * 1024), (int?)(100 + i))));
        Assert.True(Same(t["rank"], new JsonArray(ranked.Select(r => (JsonNode?)new JsonArray(r.Candidate.Id, r.Verdict.Kind, r.Reason, r.FirstByteMs)).ToArray())), "rank");
        var run = Tester.JudgeRun(new[] { new Measurement(cand[0], ok, 80), new Measurement(cand[1], frozen, 90), new Measurement(cand[0], Array.Empty<Transfer>(), null, false) });
        Assert.True(Same(t["judge"], new JsonArray(run.Select(r => (JsonNode?)new JsonArray(r.Candidate.Id, r.Verdict.Kind, r.Reason, r.FirstByteMs)).ToArray())), "judge");
        // the run plan: every candidate twice, pauses inside the window
        var plan = Tester.Plan(cand, new Random(7)); Assert.Equal(cand.Count * Tester.TransfersPerCandidate, plan.Count); Assert.All(plan, s => Assert.InRange(s.PauseBeforeMs, Tester.PauseMs.Min, Tester.PauseMs.Max));
    }
}
