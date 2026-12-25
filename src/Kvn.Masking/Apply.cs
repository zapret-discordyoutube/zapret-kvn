using System.Text.Json.Nodes;
namespace Kvn.Masking;

/// Apply the effective masking to the runtime COPIES of servers (the stored node is never edited; masking is re-applied from the current settings on every connect). Port of `masking/apply.py`.
/// Windows keeps each node's native JSON: VLESS nodes hold an Xray outbound, WireGuard/AWG nodes a sing-box endpoint with an `amnezia` object, the rest sing-box outbounds.
public static class Apply
{
    static readonly HashSet<string> NotServers = new() { "selector", "urltest", "direct", "block", "dns", "tor", "freedom", "blackhole" };

    static string SecurityOf(JsonNode? tls)
    {
        if (tls is not JsonObject o || !J.IsTrue(o["enabled"])) return "none";
        return o["reality"] is JsonObject r && J.IsTrue(r["enabled"]) ? "reality" : "tls";
    }

    public static ServerShape? ShapeOf(JsonObject outbound)
    {
        var protocol = (J.Truthy(outbound["protocol"]) ? J.Str(outbound["protocol"]) : J.StrOr(outbound["type"], "")).ToLowerInvariant();
        if (protocol.Length == 0 || NotServers.Contains(protocol)) return null;
        if (protocol == "vless")
        {
            if (outbound.ContainsKey("streamSettings") || outbound.ContainsKey("settings"))   // native Xray outbound
            {
                var stream = outbound["streamSettings"] as JsonObject ?? new JsonObject(); string? flow = null;
                if ((outbound["settings"] as JsonObject)?["vnext"] is JsonArray vnext)
                    foreach (var server in vnext) if ((server as JsonObject)?["users"] is JsonArray users) foreach (var user in users) if (flow is null && user is JsonObject u && J.Truthy(u["flow"])) flow = J.Str(u["flow"]);
                return new(MaskCore.Xray, "vless", J.StrOr(stream["network"], "tcp").ToLowerInvariant(), J.StrOr(stream["security"], "none").ToLowerInvariant(), flow);
            }
            var uri = J.StrOr(outbound["uri"], "");
            if (uri.Length > 0)
            {
                var query = Query(uri);
                return new(MaskCore.Xray, "vless", (query.GetValueOrDefault("type") is { Length: > 0 } t ? t : "tcp").ToLowerInvariant(), (query.GetValueOrDefault("security") is { Length: > 0 } sc ? sc : "none").ToLowerInvariant(), query.GetValueOrDefault("flow") is { Length: > 0 } f ? f : null);
            }
            var transport = outbound["transport"] as JsonObject ?? new JsonObject();
            return new(MaskCore.Xray, "vless", J.StrOr(transport["type"], "tcp").ToLowerInvariant(), SecurityOf(outbound["tls"]), J.Truthy(outbound["flow"]) ? J.Str(outbound["flow"]) : null);
        }
        if (ServerShape.XrayProtocols.Contains(protocol) && outbound.ContainsKey("protocol"))   // Xray-shaped VMess / Trojan
        {
            var stream = outbound["streamSettings"] as JsonObject ?? new JsonObject();
            return new(MaskCore.Xray, protocol, J.StrOr(stream["network"], "tcp").ToLowerInvariant(), J.StrOr(stream["security"], "none").ToLowerInvariant());
        }
        if (protocol is "wireguard" or "awg") return new(MaskCore.Amnezia, protocol);
        if (protocol is "hy2" or "hysteria2") return new(MaskCore.Hysteria, protocol);
        return new(MaskCore.Singbox, protocol, null, SecurityOf(outbound["tls"]));
    }

    /// `parse_qs(urlsplit(uri).query)` first values (percent-decoded, `+` is a space).
    static Dictionary<string, string> Query(string uri)
    {
        var result = new Dictionary<string, string>(); int hash = uri.IndexOf('#'); var noFragment = hash >= 0 ? uri[..hash] : uri; int q = noFragment.IndexOf('?'); if (q < 0) return result;
        foreach (var pair in noFragment[(q + 1)..].Split('&'))
        {
            if (pair.Length == 0) continue; int eq = pair.IndexOf('='); if (eq < 0) continue;   // parse_qs drops blank values by default
            var key = Uri.UnescapeDataString(pair[..eq].Replace('+', ' ')); var value = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            if (value.Length > 0 && !result.ContainsKey(key)) result[key] = value;
        }
        return result;
    }

    /// A masked copy of one server's native JSON and the notes; the input is not modified. When nothing changes the SAME object comes back.
    public static (JsonObject Outbound, List<string> Notes) ApplyServer(JsonObject outbound, MaskingSettings settings, string? serverKey)
    {
        var shape = ShapeOf(outbound); if (shape is null) return (outbound, new());
        var result = Merge.Of(settings, serverKey, shape); var notes = new List<string>(result.Notes); var masking = result.Masking;
        if (shape.Core == MaskCore.Xray && masking.Xray is not null)
        {
            var (block, emitNotes) = XrayRules.Emit(masking.Xray, shape); notes.AddRange(emitNotes);
            if (block is not null) { var copy = (JsonObject)outbound.DeepClone(); XrayRules.ApplyToOutbound(copy, block); return (copy, notes); }
        }
        else if (shape.Core == MaskCore.Amnezia && masking.WireGuard is not null)
        {
            if (KeepsOwn(outbound["amnezia"] as JsonObject) && settings.OverrideFor(serverKey).Kind != OverrideKind.Custom) { notes.Add(OwnMasking); return (outbound, notes); }
            var copy = (JsonObject)outbound.DeepClone(); copy["amnezia"] = WireGuardRules.ApplyTo(outbound["amnezia"] as JsonObject, masking.WireGuard); return (copy, notes);
        }
        else if (shape.Core == MaskCore.Singbox && masking.Singbox is not null)
        {
            var (updated, emitNotes) = SingboxRules.Emit(outbound, masking.Singbox, shape); notes.AddRange(emitNotes); return (updated, notes);
        }
        return (outbound, notes);
    }

    /// A WireGuard config that came with junk packets or signatures of its own keeps them: whoever made it matched them to its server and to the filters on the way, and the common set put over them broke configs that work in AmneziaWG
    /// (a TV box with WARP configs, 2026-12-25). A set chosen for exactly this server still wins. The same rule as Android `MaskingApplier`.
    static bool KeepsOwn(JsonObject? own) => own is not null && (new[] { "i1", "i2", "i3", "i4", "i5" }.Any(k => J.StrOr(own[k], "").Trim().Length > 0) || long.TryParse(J.StrOr(own["jc"], "0"), out var jc) && jc > 0);
    public const string OwnMasking = "В конфиге есть своя маскировка, общая к нему не применяется.";

    /// One compact line per connect; nothing when masking is off and did nothing.
    public static string? LogLine(bool enabled, int changed, IEnumerable<string> notes)
    {
        if (!enabled && changed == 0) return null;
        var counts = new List<(string Note, int Count)>();
        foreach (var n in notes) { int i = counts.FindIndex(c => c.Note == n); if (i < 0) counts.Add((n, 1)); else counts[i] = (n, counts[i].Count + 1); }
        var joined = string.Join("; ", counts.Select(c => c.Count == 1 ? c.Note : $"{c.Note} (×{c.Count})"));
        var line = $"маскировка: {(enabled ? "включена" : "выключена")}, изменено серверов: {changed}";
        return joined.Length > 0 ? $"{line}; {joined}" : line;
    }
}
