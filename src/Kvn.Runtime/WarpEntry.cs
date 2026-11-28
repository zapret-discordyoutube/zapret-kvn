using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Runtime;

/// Other WARP edges the service sends in the subscription header `zapret-warp-edges` (port of `network/warp_edges.py`): the header holds base64 of `{"v":1,"edges":[{"transport","address","port"?,"sni"?}]}`. The checked list is kept
/// next to the account file (`warp-entry-profile.json.edges`) and the hop's plan puts it into the `extra_edges` option of the `warp` endpoint, where the core tries those edges right after the account's own first two addresses.
/// The rules are the core's own (a literal IP, a known transport, a TLS name of letters, digits, dots and hyphens, at most 16): a list that comes from the network must never be able to break a start, so everything unusable is dropped silently.
public static class WarpEdges
{
    public const string Header = "zapret-warp-edges"; public const int MaxEdges = 16, MaxHeaderBytes = 32 * 1024;
    public static readonly string[] Transports = { "wireguard", "masque-http2", "masque-quic" };
    static readonly Regex Sni = new("^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$", RegexOptions.Compiled);
    public static string EdgesPath(string profile) => profile + ".edges";

    static bool TruthyNode(JsonNode? n) => n switch { null => false, JsonValue v when v.TryGetValue<bool>(out var b) => b, JsonValue v when v.TryGetValue<string>(out var s) => s.Length > 0, JsonValue v => decimal.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d != 0 : true, JsonArray a => a.Count > 0, JsonObject o => o.Count > 0, _ => true };
    static bool IsInt(JsonNode? n, out long v) { v = 0; return n is JsonValue j && !j.TryGetValue<string>(out _) && !j.TryGetValue<bool>(out _) && j.ToJsonString() is var raw && raw.All(c => char.IsAsciiDigit(c) || c == '-') && long.TryParse(raw, out v); }

    /// The usable edges of a decoded list, in order, duplicates dropped, at most `MaxEdges`.
    public static JsonArray Valid(JsonNode? edges)
    {
        var result = new JsonArray(); var seen = new HashSet<string>(StringComparer.Ordinal);
        if (edges is not JsonArray list) return result;
        foreach (var edge in list)
        {
            if (result.Count >= MaxEdges) break;
            if (edge is not JsonObject o) continue;
            var transport = o["transport"] is JsonValue t && t.TryGetValue<string>(out var ts) ? ts : null; var address = o["address"] is JsonValue a && a.TryGetValue<string>(out var s) ? s : null;
            if (transport is null || !Transports.Contains(transport) || address is null) continue;
            if (!XrayOutbound.LooksLikeIp(address, out _)) continue;   // a literal IP only: no attempt may need DNS
            long port = 0; if (o.ContainsKey("port")) { if (!IsInt(o["port"], out port) || port < 0 || port > 65535) continue; }
            string sni = ""; if (o.ContainsKey("sni")) { if (o["sni"] is JsonValue sv && sv.TryGetValue<string>(out var ss)) sni = ss; else if (TruthyNode(o["sni"])) continue; }
            if (sni.Length > 0 && (transport == "wireguard" || !Sni.IsMatch(sni))) continue;
            var item = new JsonObject { ["transport"] = transport, ["address"] = address }; if (port != 0) item["port"] = port; if (sni.Length > 0) item["sni"] = sni;
            if (seen.Add(item.ToJsonString())) result.Add(item);
        }
        return result;
    }

    /// The edges kept for this account; a missing or broken file is no list at all.
    public static JsonArray Load(string profile)
    {
        try { return JsonNode.Parse(File.ReadAllText(EdgesPath(profile))) is JsonObject o ? Valid(o["edges"]) : new JsonArray(); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { return new JsonArray(); }
    }

    /// Take the list from the headers: none (no header), invalid, same, written. An empty valid list removes the file.
    public static string Apply(IReadOnlyDictionary<string, string> headers, string directory)
    {
        var value = headers.FirstOrDefault(kv => string.Equals(kv.Key, Header, StringComparison.OrdinalIgnoreCase)).Value;
        if (value is null || value.Trim().Length == 0) return "none";
        if (value.Length > MaxHeaderBytes) return "invalid";
        JsonNode? document; var text = value.Trim();
        if (text.Length % 4 != 0 || !Regex.IsMatch(text, "^[A-Za-z0-9+/]*={0,2}$")) return "invalid";
        try { document = JsonNode.Parse(new System.Text.UTF8Encoding(false, true).GetString(Convert.FromBase64String(text))); } catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or System.Text.DecoderFallbackException) { return "invalid"; }
        if (document is not JsonObject d || !(d["v"] is JsonValue v && IsInt(v, out var version) && version == 1) || d["edges"] is not JsonArray) return "invalid";
        var edges = Valid(d["edges"]); var target = EdgesPath(Path.Combine(directory, "warp-entry-profile.json"));
        if (edges.Count == 0) { if (!File.Exists(target)) return "same"; try { File.Delete(target); return "written"; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "same"; } }   // nothing to remove: "same", like the OSError of unlink
        var json = new JsonObject { ["v"] = 1, ["edges"] = edges }.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        try { if (File.Exists(target) && File.ReadAllText(target) == json) return "same"; } catch (IOException) { }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!); var tmp = Path.Combine(Path.GetDirectoryName(target)!, ".warp-edges-" + Guid.NewGuid().ToString("N")[..8]);
        try { File.WriteAllText(tmp, json); File.Move(tmp, target, true); } catch { try { File.Delete(tmp); } catch (IOException) { } throw; }
        return "written";
    }
}

public sealed record EntryHopResult(int Chained, int Rerouted) { public bool Active => Chained + Rerouted > 0; }

/// WARP as the entry hop to our server (port of `engines/singbox/warp_entry.py`): device -> Cloudflare WARP -> our server -> internet; the provider sees only Cloudflare, never the server address. Everything stays in sing-box, the gasket:
/// WARP is the core's `warp` endpoint (core patch gives it `mtu` and `profile.cache_path`). This module only edits the runtime config; the stored node is never touched. How each protocol owner gets in without any change to its native core:
/// sing-box native outbounds: `detour` to the hop; the official hysteria client: the planner's rule `process_path -> direct` points to the hop instead; Xray (hybrid): it dials through the protect inbound, whose rule `inbound: protect -> direct`
/// points to the hop. Owner rule: WARP is an ENTRY only, never an exit and never a server to pick. `Violations` therefore allows exactly three uses of the hop's tag: a server's `detour`, the endpoint's own tag, and the two sidecar rules in
/// their exact planner shape. Anything else (selector member, other route rule, `route.final`, user JSON) is refused. Direct traffic never enters WARP.
public static class WarpEntry
{
    public const string Tag = "kvn-warp-entry";
    /// A direct outbound used only to register the WARP account (`profile.detour`): the registration is a plain Go HTTP request of sing-box.exe, which the TUN would capture and send toward the very hop that waits for it.
    public const string ApiTag = "kvn-warp-api";
    /// Hysteria2 datagrams of 1252 bytes make a 1300-byte packet over IPv6, which does not fit the core's default 1280; 1330 fits and stays under 1500 with WireGuard's 80 bytes of IPv6 overhead.
    public const int Mtu = 1330;
    static readonly HashSet<string> LocalTypes = new() { "direct", "block", "dns", "selector", "urltest", "warp" };
    static readonly HashSet<string> SidecarRuleKeys = new() { "process_path", "inbound", "outbound", "action" };

    /// Noise before the handshake: a few junk datagrams and a first packet shaped like a DNS query to a Russian domain. The initiator alone sends them, so Cloudflare's plain WireGuard server ignores them and answers the handshake.
    public static JsonObject Noise() => new() { ["jc"] = 3, ["jmin"] = 10, ["jmax"] = 30, ["i1"] = "<r 2><b 0x010000010000000000000679616e6465780272750000010001>" };

    static bool IsIp(string value) { var host = value.Trim().Trim('[', ']'); var p = host.Split('%')[0]; return XrayOutbound.LooksLikeIp(p, out _); }
    static bool IsLoopback(string value)
    {
        var host = value.Trim().Trim('[', ']').Split('%')[0].ToLowerInvariant(); if (host == "localhost") return true;
        return XrayOutbound.LooksLikeIp(host, out var ip) && System.Net.IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip : ip);
    }
    static bool IsName(string value) { var host = value.Trim().Trim('[', ']'); return host.Length > 0 && !IsIp(host) && !IsLoopback(host); }
    static HashSet<string> Normalized(IEnumerable<string>? paths) => (paths ?? Array.Empty<string>()).Select(p => p.ToLowerInvariant()).ToHashSet();
    static List<string> StringList(JsonNode? n) => n switch { JsonValue v when v.TryGetValue<string>(out var s) => new() { s }, JsonArray a => a.Select(x => x is JsonValue xv && xv.TryGetValue<string>(out var xs) ? xs : x?.ToJsonString() ?? "None").ToList(), _ => new() };
    static string? StringOf(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// Exactly the planner's shape: only `process_path` / `inbound` / `outbound`, and every value is one of ours.
    static bool IsSidecarRule(JsonObject rule, HashSet<string> paths, HashSet<string> inbounds)
    {
        if (!rule.All(kv => SidecarRuleKeys.Contains(kv.Key)) || (rule.ContainsKey("action") ? StringOf(rule["action"]) : "route") != "route") return false;
        var rulePaths = StringList(rule["process_path"]); var ruleInbounds = StringList(rule["inbound"]);
        if (rulePaths.Count == 0 && ruleInbounds.Count == 0) return false;
        return rulePaths.Select(p => p.ToLowerInvariant()).All(paths.Contains) && ruleInbounds.All(inbounds.Contains);
    }

    static bool DialsServer(JsonObject outbound)
    {
        var kind = StringOf(outbound["type"]); if (kind is null || LocalTypes.Contains(kind) || !outbound.ContainsKey("server")) return false;
        if (IsLoopback(outbound["server"] is JsonValue sv && sv.TryGetValue<string>(out var ss) ? ss : outbound["server"]?.ToJsonString() ?? "None")) return false;   // the relay to a local helper: the helper behind it is the one that dials out
        var detour = outbound["detour"]; return detour is null || StringOf(detour) == Tag;   // another detour means this is not the first link of its chain; our own tag is not "another"
    }

    static JsonObject Chain(JsonObject outbound, string? resolver)
    {
        var updated = (JsonObject)outbound.DeepClone(); updated["detour"] = Tag;
        var server = updated["server"] is JsonValue sv && sv.TryGetValue<string>(out var s) ? s : updated["server"]?.ToJsonString() ?? "None";
        if (!string.IsNullOrEmpty(resolver) && !updated.ContainsKey("domain_resolver") && !IsIp(server)) updated["domain_resolver"] = resolver;
        return updated;
    }

    /// One DNS rule at the top: these names resolve through `resolver`, outside the tunnel. Rebuilt on every call.
    static void PinNames(JsonObject payload, List<string> names, string resolver)
    {
        if (payload["dns"] is not JsonObject dns) return;
        if (!dns.ContainsKey("rules")) dns["rules"] = new JsonArray(); if (dns["rules"] is not JsonArray rules) return;
        var wanted = names.ToHashSet();
        for (int i = rules.Count - 1; i >= 0; i--)
            if (rules[i] is JsonObject r && r.Count == 3 && r.ContainsKey("domain") && r.ContainsKey("action") && r.ContainsKey("server") && StringOf(r["server"]) == resolver && r["domain"] is JsonArray d && d.All(x => StringOf(x) is { } xs && wanted.Contains(xs))) rules.RemoveAt(i);
        if (names.Count > 0) rules.Insert(0, new JsonObject { ["domain"] = new JsonArray(names.Select(n => (JsonNode?)n).ToArray()), ["action"] = "route", ["server"] = resolver });
    }

    /// Lead servers through the hop; add the hop endpoint only if something enters through it. `helperServerNames` are the names a sidecar (Xray) asks the hop to dial: the hop's WireGuard endpoint resolves a domain destination itself through the
    /// router's DNS rules, and the template's rules end at the proxied DNS, which waits for the very connection being opened. With a `resolver` every server name the hop dials therefore gets a DNS rule to that direct resolver.
    /// `poolOutbounds` are the native servers of the connection pool (they live in the provider file, not in `outbounds`), chained in place too.
    public static EntryHopResult Apply(JsonObject payload, string profilePath, string? resolver = null, IEnumerable<string>? sidecarProcessPaths = null, IEnumerable<string>? sidecarInbounds = null, JsonArray? poolOutbounds = null, IEnumerable<string>? helperServerNames = null)
    {
        var paths = Normalized(sidecarProcessPaths); var inbounds = (sidecarInbounds ?? Array.Empty<string>()).ToHashSet();
        var endpoints = new List<JsonNode?>(); if (payload["endpoints"] is JsonArray eps) foreach (var e in eps) if (!(e is JsonObject eo && StringOf(eo["tag"]) == Tag)) endpoints.Add(e?.DeepClone());
        int chained = 0; var outbounds = payload["outbounds"] as JsonArray ?? new JsonArray();
        for (int i = outbounds.Count - 1; i >= 0; i--) if (outbounds[i] is JsonObject o && StringOf(o["tag"]) == ApiTag) outbounds.RemoveAt(i);
        foreach (var group in new[] { outbounds, poolOutbounds ?? new JsonArray() })
            for (int i = 0; i < group.Count; i++)
                if (group[i] is JsonObject ob && DialsServer(ob)) { group[i] = Chain(ob, resolver); chained++; }
        int rerouted = 0;
        if (payload["route"] is JsonObject route && route["rules"] is JsonArray rules)
            foreach (var r in rules) if (r is JsonObject rule && StringOf(rule["outbound"]) is "direct" or Tag && IsSidecarRule(rule, paths, inbounds)) { rule["outbound"] = Tag; rerouted++; }
        if (chained + rerouted > 0 && !string.IsNullOrEmpty(resolver))
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in new[] { outbounds, poolOutbounds ?? new JsonArray() })
                foreach (var o in group) if (o is JsonObject ob && StringOf(ob["detour"]) == Tag && ob["server"] is { } sv) { var s = StringOf(sv) ?? sv.ToJsonString(); if (IsName(s)) names.Add(s.Trim().ToLowerInvariant()); }
            foreach (var n in helperServerNames ?? Array.Empty<string>()) if (IsName(n)) names.Add(n.Trim().ToLowerInvariant());
            PinNames(payload, names.OrderBy(x => x, StringComparer.Ordinal).ToList(), resolver);
        }
        if (chained + rerouted > 0)
        {
            var api = new JsonObject { ["type"] = "direct", ["tag"] = ApiTag }; if (!string.IsNullOrEmpty(resolver)) api["domain_resolver"] = resolver;
            outbounds.Add(api); payload["outbounds"] = outbounds;
            var hop = new JsonObject { ["type"] = "warp", ["tag"] = Tag, ["mtu"] = Mtu, ["amnezia"] = Noise(), ["profile"] = new JsonObject { ["cache_path"] = profilePath, ["detour"] = ApiTag } };
            // Other edges the service sent (header zapret-warp-edges): tried right after the account's own first two addresses.
            var extra = WarpEdges.Load(profilePath); if (extra.Count > 0) hop["extra_edges"] = extra;
            endpoints.Add(hop);
        }
        if (endpoints.Count > 0 || payload.ContainsKey("endpoints")) payload["endpoints"] = new JsonArray(endpoints.ToArray());
        return new EntryHopResult(chained, rerouted);
    }

    /// Places where the hop's tag is used as anything but an entry. Empty means it is an entry only.
    public static List<string> Violations(JsonObject payload, IEnumerable<string>? sidecarProcessPaths = null, IEnumerable<string>? sidecarInbounds = null, JsonArray? poolOutbounds = null)
    {
        var paths = Normalized(sidecarProcessPaths); var inbounds = (sidecarInbounds ?? Array.Empty<string>()).ToHashSet(); var found = new List<string>();
        void Walk(JsonNode? node, string path, bool allowDetour, bool allowTag)
        {
            switch (node)
            {
                case JsonObject o: foreach (var (key, value) in o) { if (StringOf(value) == Tag && ((allowDetour && key == "detour") || (allowTag && key == "tag"))) continue; Walk(value, $"{path}.{key}", allowDetour, allowTag); } break;
                case JsonArray a: for (int i = 0; i < a.Count; i++) Walk(a[i], $"{path}[{i}]", allowDetour, allowTag); break;
                default: if (StringOf(node) == Tag) found.Add(path); break;
            }
        }
        foreach (var (key, value) in payload)
        {
            if (key == "outbounds") Walk(value, key, true, false);
            else if (key == "endpoints") Walk(value, key, true, true);
            else if (key == "dns") Walk(value, key, true, false);
            else if (key == "route") WalkRoute(value, key, paths, inbounds, Walk);
            else Walk(value, key, false, false);
        }
        if (poolOutbounds is not null) Walk(poolOutbounds, "pool", true, false);
        return found;
    }

    static void WalkRoute(JsonNode? route, string path, HashSet<string> paths, HashSet<string> inbounds, Action<JsonNode?, string, bool, bool> walk)
    {
        if (route is not JsonObject r) { walk(route, path, false, false); return; }
        foreach (var (key, value) in r)
        {
            if (key != "rules" || value is not JsonArray list) { walk(value, $"{path}.{key}", false, false); continue; }
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is JsonObject rule && StringOf(rule["outbound"]) == Tag && IsSidecarRule(rule, paths, inbounds)) continue;
                walk(list[i], $"{path}.rules[{i}]", false, false);
            }
        }
    }
}
