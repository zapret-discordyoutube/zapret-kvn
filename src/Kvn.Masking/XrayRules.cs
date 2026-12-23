using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Masking;

/// Xray-core connection shaping (mux.cool, XHTTP xmux, finalmask TCP fragment, carried packet tricks). Limits from the pinned xray-core; port of `masking/xray.py`.
public static class XrayRules
{
    public const int MaxConcurrency = 1024, CoreMinEffectiveConcurrency = 128, DesyncMaxOffset = 1400, DesyncMaxTtl = 32;
    public static readonly string[] Udp443Modes = { "reject", "allow", "skip" }, DesyncMethods = { "fake", "disorder", "split", "oob" };
    static readonly Regex Hostname = new(@"^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$", RegexOptions.Compiled);

    public static List<Problem> Validate(XrayShaping s)
    {
        var problems = new List<Problem>();
        if (s.Mux is { } mux)
        {
            if (mux.Concurrency < 1 || mux.Concurrency > MaxConcurrency) problems.Add(new("mux.concurrency", $"Потоков на соединение: от 1 до {MaxConcurrency}."));
            else if (mux.Concurrency < CoreMinEffectiveConcurrency) problems.Add(new("mux.concurrency", $"Xray поднимает любое значение до {CoreMinEffectiveConcurrency}: меньше задать нельзя, mux либо включён, либо выключен.", false));
            if (mux.XudpConcurrency < -1 || mux.XudpConcurrency > MaxConcurrency) problems.Add(new("mux.xudpConcurrency", $"XUDP: -1 (выключен), 0 (внутри mux) или до {MaxConcurrency}."));
            if (!Udp443Modes.Contains(mux.XudpProxyUdp443)) problems.Add(new("mux.xudpProxyUDP443", "QUIC в mux: reject, allow или skip."));
        }
        if (s.Xmux is { } xmux)
        {
            if (xmux.MaxConnections is { End: > 0 } && xmux.MaxConcurrency is { End: > 0 }) problems.Add(new("xmux.maxConnections", "maxConnections и maxConcurrency нельзя задать вместе: Xray не запустится."));
            if (xmux.HKeepAlivePeriod is < 0) problems.Add(new("xmux.hKeepAlivePeriod", "Период keep-alive не может быть отрицательным."));
        }
        if (s.Fragment is { } fragment)
        {
            var packets = fragment.Packets.Trim().ToLowerInvariant();
            if (packets != "tlshello") { var span = Span.Parse(packets); if (span is null || span.Value.Start == 0) problems.Add(new("fragment.packets", "Пакеты: tlshello или номера записей от 1, например 1-3.")); }
            if (fragment.Length.Start == 0) problems.Add(new("fragment.length", "Длина куска должна быть больше 0."));
        }
        if (s.Desync is { Enabled: true } desync) problems.AddRange(ValidateDesync(desync));
        return problems;
    }

    /// The `{"mux", "xmux", "finalmask", "desync"}` block for this server, or null, plus the notes.
    public static (JsonObject? Block, List<string> Notes) Emit(XrayShaping s, ServerShape shape)
    {
        var notes = new List<string>();
        if (!s.Enabled || shape.Core != MaskCore.Xray) return (null, notes);
        var block = new JsonObject();
        if (s.Mux is { Enabled: true } mux)
        {
            if (shape.Protocol == "trojan") notes.Add("Mux не включён: в Xray он есть только для VLESS и VMess.");
            else if (shape.IsMultiplexedTransport) notes.Add($"Mux не включён: {shape.Network} уже мультиплексирует потоки, для XHTTP есть xmux.");
            else block["mux"] = MuxJson(mux, shape, notes);
        }
        if (s.Xmux is { } xmux)
        {
            if (shape.IsXhttp) block["xmux"] = XmuxJson(xmux); else notes.Add("xmux не применён: сервер не XHTTP.");
        }
        if (s.Fragment is { Enabled: true } fragment)
        {
            if (shape.IsTcpStream)
            {
                block["finalmask"] = FinalmaskJson(fragment);
                if (shape.Security == "reality") notes.Add("Фрагментация с REALITY: куски режет ядро ниже REALITY, проверьте подбором.");
            }
            else notes.Add($"Фрагментация не применена: {shape.Network} идёт не по TCP.");
        }
        if (s.Desync is { Enabled: true } desync)
        {
            if (!shape.IsTcpStream) notes.Add($"Пакеты-обманки не применены: {shape.Network} идёт не по TCP.");
            else if (!DesyncPlan.WindowsMethods.Contains(desync.Method)) notes.Add("Пакеты-обманки не применены: OOB на Windows нет.");
            else block["desync"] = DesyncPlan.PlanJson(desync);
        }
        return (block.Count > 0 ? block : null, notes);
    }

    static JsonObject MuxJson(MuxCool mux, ServerShape shape, List<string> notes)
    {
        var result = new JsonObject { ["enabled"] = true };
        if (shape.IsVision) { result["concurrency"] = -1; notes.Add("С XTLS Vision в mux идёт только UDP (XUDP): сервер рвёт TCP внутри mux."); }
        else result["concurrency"] = Math.Max(1L, Math.Min((long)MaxConcurrency, mux.Concurrency));
        result["xudpConcurrency"] = mux.XudpConcurrency; result["xudpProxyUDP443"] = mux.XudpProxyUdp443;
        if (mux.XudpProxyUdp443 == "reject") notes.Add("QUIC (UDP 443) в mux отклоняется: приложения перейдут на TCP.");
        return result;
    }

    public static JsonObject XmuxJson(Xmux x)
    {
        var result = new JsonObject();
        foreach (var (key, value) in new[] { ("maxConcurrency", x.MaxConcurrency), ("maxConnections", x.MaxConnections), ("cMaxReuseTimes", x.CMaxReuseTimes), ("hMaxRequestTimes", x.HMaxRequestTimes), ("hMaxReusableSecs", x.HMaxReusableSecs) })
            if (value is { } v) result[key] = v.ToString();
        if (x.HKeepAlivePeriod is { } k) result["hKeepAlivePeriod"] = k;
        return result;
    }

    static JsonObject FinalmaskJson(XrayFragment f)
    {
        var settings = new JsonObject { ["packets"] = f.Packets.Trim().ToLowerInvariant(), ["length"] = f.Length.ToString(), ["delay"] = f.Delay.ToString() };
        if (f.MaxSplit is { } m) settings["maxSplit"] = m.ToString();
        return new JsonObject { ["tcp"] = new JsonArray(new JsonObject { ["type"] = "fragment", ["settings"] = settings }) };
    }

    /// Merge the block into a native Xray outbound in place, by name (same as Android patch 0016).
    public static void ApplyToOutbound(JsonObject outbound, JsonObject block)
    {
        if (outbound["streamSettings"] is not JsonObject stream) { stream = new JsonObject(); outbound["streamSettings"] = stream; }
        foreach (var (key, value) in block)
        {
            var copy = value?.DeepClone();
            switch (key)
            {
                case "mux": outbound["mux"] = copy; break;
                case "finalmask": stream["finalmask"] = copy; break;
                case "desync": outbound[Kvn.Runtime.Desync.CarryKey] = copy; break;
                case "xmux":
                    var settingsKey = stream["xhttpSettings"] is JsonObject ? "xhttpSettings" : "splithttpSettings";
                    if (stream[settingsKey] is not JsonObject xhttp) { xhttp = new JsonObject(); stream["xhttpSettings"] = xhttp; }
                    (xhttp["extra"] as JsonObject ?? xhttp)["xmux"] = copy; break;
                default: throw new ArgumentException($"unknown xray masking key: {key}");
            }
        }
    }

    /// The limits of `kvndesync.Parse`; OOB is Android-only.
    public static List<Problem> ValidateDesync(DesyncSection d)
    {
        var problems = new List<Problem>();
        if (!DesyncMethods.Contains(d.Method)) problems.Add(new("desync.method", "Способ: fake, disorder, split или oob."));
        var splitAt = d.SplitAt.Trim().ToLowerInvariant();
        if (splitAt != "sni" && !(splitAt.Length > 0 && splitAt.All(char.IsAsciiDigit) && int.TryParse(splitAt, out var n) && n >= 1 && n <= DesyncMaxOffset)) problems.Add(new("desync.splitAt", $"Место разреза: sni или номер байта от 1 до {DesyncMaxOffset}."));
        if (d.Method == "fake")
        {
            if (d.FakeTtl < 1 || d.FakeTtl > DesyncMaxTtl) problems.Add(new("desync.fakeTtl", $"TTL обманки: от 1 до {DesyncMaxTtl}."));
            if (!Hostname.IsMatch(d.FakeSni.Trim().ToLowerInvariant())) problems.Add(new("desync.fakeSni", "Имя в обманке: домен, например vk.com."));
        }
        if (d.Method == "oob") problems.Add(new("desync.method", "OOB на Windows нет: выберите обманку, беспорядок или разрез."));
        return problems;
    }
}
