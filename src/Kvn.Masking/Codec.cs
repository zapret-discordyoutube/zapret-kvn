using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Masking;

/// Storage and exchange format of masking settings, identical to Android `MaskingCodec` (port of `masking/codec.py`):
/// `{"schema":1,"enabled":false,"global":{...},"overrides":{"<server key>":"off"|{"custom":{...}}}}`. Reading is tolerant (a malformed field reads as absent, never a crash or an invented value);
/// unknown top-level keys of the previous document are carried over on write, so settings of a newer build survive a rollback.
public static class Codec
{
    public const int Schema = 1;
    static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static MaskingSettings DecodeText(string? text)
    {
        try { return !string.IsNullOrEmpty(text) && JsonNode.Parse(text) is JsonObject root ? Decode(root) : MaskingSettings.Off; } catch (JsonException) { return MaskingSettings.Off; }
    }

    public static string EncodeText(MaskingSettings settings, string? previous = null)
    {
        JsonObject? prev = null; try { prev = string.IsNullOrEmpty(previous) ? null : JsonNode.Parse(previous) as JsonObject; } catch (JsonException) { }
        return Encode(settings, prev).ToJsonString(Compact);
    }

    public static MaskingSettings Decode(JsonObject root)
    {
        var overrides = new Dictionary<string, MaskingOverride>();
        if (J.Obj(root, "overrides") is { } map) foreach (var (key, value) in map) if (DecodeOverride(value) is { } o) overrides[key] = o;
        return new MaskingSettings(J.Bool(root, "enabled") ?? false, J.Obj(root, "global") is { } g ? DecodeMasking(g) : MaskSet.None, overrides);
    }

    public static JsonObject Encode(MaskingSettings settings, JsonObject? previous = null)
    {
        var overrides = new JsonObject();
        foreach (var key in settings.Overrides.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var value = settings.Overrides[key];
            if (value.Kind == OverrideKind.Off) overrides[key] = "off";
            else if (value.Kind == OverrideKind.Custom) overrides[key] = new JsonObject { ["custom"] = EncodeMasking(value.Content) };
        }
        var result = new JsonObject { ["schema"] = Schema, ["enabled"] = settings.Enabled, ["global"] = EncodeMasking(settings.Global), ["overrides"] = overrides };
        if (previous is not null) foreach (var (key, value) in previous) if (!result.ContainsKey(key)) result[key] = value?.DeepClone();
        return result;
    }

    static MaskingOverride? DecodeOverride(JsonNode? value)
    {
        if (value is JsonValue v && v.TryGetValue<string>(out var s)) return s == "off" ? MaskingOverride.Off : s == "inherit" ? MaskingOverride.Inherit : null;
        if (value is JsonObject o && o["custom"] is JsonObject custom) return new MaskingOverride(OverrideKind.Custom, DecodeMasking(custom));
        return null;
    }

    public static JsonObject EncodeMasking(MaskSet m)
    {
        var result = new JsonObject();
        if (m.WireGuard is { } wg)
        {
            var o = new JsonObject { ["enabled"] = wg.Enabled };
            if (wg.Jc is { } jc) o["jc"] = jc; if (wg.Jmin is { } jmin) o["jmin"] = jmin; if (wg.Jmax is { } jmax) o["jmax"] = jmax;
            foreach (var key in WireGuardRules.SignatureKeys) if (wg.Signatures.TryGetValue(key, out var chain)) o[key] = chain;
            result["wireguard"] = o;
        }
        if (m.Xray is { } x)
        {
            var o = new JsonObject { ["enabled"] = x.Enabled };
            if (x.Mux is { } mux) o["mux"] = new JsonObject { ["enabled"] = mux.Enabled, ["concurrency"] = mux.Concurrency, ["xudpConcurrency"] = mux.XudpConcurrency, ["xudpProxyUDP443"] = mux.XudpProxyUdp443 };
            if (x.Xmux is { } xmux) o["xmux"] = XrayRules.XmuxJson(xmux);
            if (x.Fragment is { } f)
            {
                var e = new JsonObject { ["enabled"] = f.Enabled, ["packets"] = f.Packets, ["length"] = f.Length.ToString(), ["delay"] = f.Delay.ToString() };
                if (f.MaxSplit is { } ms) e["maxSplit"] = ms.ToString(); o["fragment"] = e;
            }
            if (x.Desync is { } d) o["desync"] = new JsonObject { ["enabled"] = d.Enabled, ["method"] = d.Method, ["splitAt"] = d.SplitAt, ["fakeTtl"] = d.FakeTtl, ["fakeSni"] = d.FakeSni };
            result["xray"] = o;
        }
        if (m.Singbox is { } sb)
        {
            var o = new JsonObject { ["enabled"] = sb.Enabled, ["fragment"] = sb.Fragment, ["recordFragment"] = sb.RecordFragment };
            if (sb.FallbackDelayMs is { } d) o["fallbackDelayMs"] = d; result["singbox"] = o;
        }
        return result;
    }

    static bool Flag(JsonObject o) => J.Bool(o, "enabled") ?? true;
    static string NonEmpty(JsonObject o, string key, string fallback) => J.String(o, key) is { Length: > 0 } s ? s : fallback;

    public static MaskSet DecodeMasking(JsonObject root)
    {
        WireGuardMasking? wireguard = null; XrayShaping? xray = null; SingboxFragment? singbox = null;
        if (J.Obj(root, "wireguard") is { } w)
        {
            var sigs = new Dictionary<string, string>(); foreach (var key in WireGuardRules.SignatureKeys) if (J.String(w, key) is { } s) sigs[key] = s;
            wireguard = new WireGuardMasking { Enabled = Flag(w), Jc = J.Int(w, "jc"), Jmin = J.Int(w, "jmin"), Jmax = J.Int(w, "jmax"), Signatures = sigs };
        }
        if (J.Obj(root, "xray") is { } xr)
        {
            var mux = J.Obj(xr, "mux"); var xmux = J.Obj(xr, "xmux"); var fragment = J.Obj(xr, "fragment"); var desync = J.Obj(xr, "desync");
            var md = new MuxCool(); var fd = new XrayFragment();
            xray = new XrayShaping
            {
                Enabled = Flag(xr),
                Mux = mux is null ? null : new MuxCool { Enabled = Flag(mux), Concurrency = J.Int(mux, "concurrency") ?? md.Concurrency, XudpConcurrency = J.Int(mux, "xudpConcurrency") ?? md.XudpConcurrency, XudpProxyUdp443 = NonEmpty(mux, "xudpProxyUDP443", md.XudpProxyUdp443) },
                Xmux = xmux is null ? null : new Xmux { MaxConcurrency = J.SpanOf(xmux, "maxConcurrency"), MaxConnections = J.SpanOf(xmux, "maxConnections"), CMaxReuseTimes = J.SpanOf(xmux, "cMaxReuseTimes"), HMaxRequestTimes = J.SpanOf(xmux, "hMaxRequestTimes"), HMaxReusableSecs = J.SpanOf(xmux, "hMaxReusableSecs"), HKeepAlivePeriod = J.Int(xmux, "hKeepAlivePeriod") },
                Fragment = fragment is null ? null : new XrayFragment { Enabled = Flag(fragment), Packets = NonEmpty(fragment, "packets", fd.Packets), Length = J.SpanOf(fragment, "length") ?? fd.Length, Delay = J.SpanOf(fragment, "delay") ?? fd.Delay, MaxSplit = J.SpanOf(fragment, "maxSplit") },
                Desync = desync is null ? null : DecodeDesync(desync),
            };
        }
        if (J.Obj(root, "singbox") is { } sb)
            singbox = new SingboxFragment { Enabled = Flag(sb), Fragment = J.Bool(sb, "fragment") ?? true, RecordFragment = J.Bool(sb, "recordFragment") ?? false, FallbackDelayMs = J.Int(sb, "fallbackDelayMs") };
        return new MaskSet { WireGuard = wireguard, Xray = xray, Singbox = singbox };
    }

    static DesyncSection DecodeDesync(JsonObject o)
    {
        var d = new DesyncSection();
        return new DesyncSection { Enabled = Flag(o), Method = NonEmpty(o, "method", d.Method), SplitAt = NonEmpty(o, "splitAt", d.SplitAt), FakeTtl = J.Int(o, "fakeTtl") ?? d.FakeTtl, FakeSni = NonEmpty(o, "fakeSni", d.FakeSni) };
    }
}
