using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Domain;
using Kvn.Import;
namespace Kvn.Runtime;

/// What the planner needs to know about the selected server. The id is only used for a log label (hashed), never as an address.
public sealed record PlanNode(string Id, string Name, string Scheme, string Server, int Port, string Link, JsonObject Outbound)
{
    public ProtocolCore Core => ProtocolOwner.Of(new NodeInfo(Scheme, Outbound["protocol"]?.GetValue<string>(), Outbound["type"]?.GetValue<string>()));
    public static PlanNode From(ImportedNode n, string id) => new(id, n.Name, n.Scheme, n.Server, n.Port, n.Link, n.Outbound);
}

/// Port of the planning half of `engines/singbox/runtime_planner.py`. A pure function of (template, node, environment): no sockets, no
/// randomness, no clock. Cores are ported one by one, each proven against the recorded Python plans; the rest throw NotPortedException.
public static class RuntimePlanner
{
    public const int HysteriaSidecarRelayPort = 11809;
    public const string ProxyHost = "127.0.0.1";

    public static JsonObject PlanTun(SingboxDocument doc, PlanNode? node, IPlanEnvironment env, string sourcePath)
    {
        var (runtime, sel, clash) = SingboxContracts.ApplyForTun(doc, env);
        return PlanRuntimeOutbound(doc, runtime, node, sel, clash, env, sourcePath);
    }

    public static JsonObject PlanProxy(SingboxDocument doc, PlanNode? node, IPlanEnvironment env, string sourcePath)
    {
        var (runtime, sel, clash) = SingboxContracts.ApplyForProxy(doc, env);
        return PlanRuntimeOutbound(doc, runtime, node, sel, clash, env, sourcePath);
    }

    static JsonObject NewPlan(string outcome, SingboxDocument doc, string sourcePath, JsonObject runtime, bool hasProxy, bool used, ProxyPortSelection sel, int clash) => new()
    {
        ["outcome"] = outcome, ["source_path"] = sourcePath, ["text_hash"] = doc.TextHash, ["singbox_config"] = runtime, ["has_proxy_outbound"] = hasProxy, ["used_selected_node"] = used,
        ["xray_sidecar"] = null, ["hysteria_sidecar"] = null, ["amnezia_sidecar"] = null, ["naive_sidecar"] = null,
        ["requested_socks_port"] = sel.RequestedSocksPort, ["requested_http_port"] = sel.RequestedHttpPort, ["socks_port"] = sel.SocksPort, ["http_port"] = sel.HttpPort, ["clash_api_port"] = clash,
        ["selector_tags"] = null, ["provider_payload"] = null, ["selected_outbound_tag"] = "", ["hybrid_relay_selector_tags"] = new JsonArray(), ["hybrid_relay_selected_tag"] = "",
        ["slot_plans"] = new JsonArray(), ["warp_entry"] = null, ["warp_udp_relays"] = new JsonArray(), ["warp_entry_millis"] = 0,
    };

    static int? FindProxyOutboundIndex(JsonNode? outbounds)
    {
        if (outbounds is not JsonArray a) return null;
        for (int i = 0; i < a.Count; i++) if (a[i] is JsonObject o && (o["tag"]?.ToString() ?? "") == "proxy") return i;
        return null;
    }

    static JsonObject PlanRuntimeOutbound(SingboxDocument doc, JsonObject runtime, PlanNode? node, ProxyPortSelection sel, int clash, IPlanEnvironment env, string sourcePath)
    {
        var outbounds = runtime["outbounds"] as JsonArray;
        if (outbounds != null && outbounds.Any(i => i is JsonObject o && o["type"]?.ToString() == "wireguard")) throw new ArgumentException("WireGuard в outbounds устарел; используйте клиентский endpoint в endpoints. Возврат к native WG отключён.");
        var proxyIndex = FindProxyOutboundIndex(outbounds);
        if (runtime["endpoints"] is JsonArray eps && eps.Any(i => i is JsonObject o && o["type"]?.ToString() == "wireguard")) throw new NotPortedException("raw WireGuard endpoint in the template");
        if (proxyIndex is null) { DnsContract.Validate(runtime); return NewPlan("native_singbox", doc, sourcePath, runtime, false, false, sel, clash); }
        if (node is null) throw new ArgumentException("В конфиге есть outbound tag `proxy`. Выберите сервер для запуска sing-box.");
        return node.Core switch
        {
            ProtocolCore.Hysteria => PlanHysteriaSidecar(doc, runtime, proxyIndex.Value, node, sel, clash, env, sourcePath),
            ProtocolCore.Amnezia => PlanAmneziaSidecar(doc, runtime, proxyIndex.Value, node, sel, clash, env, sourcePath),
            ProtocolCore.Xray => throw new NotPortedException("hybrid Xray sidecar plan"),
            ProtocolCore.Naive => throw new NotPortedException("Naive sidecar plan"),
            _ => throw new NotPortedException("native sing-box outbound plan"),
        };
    }

    /// `_ensure_process_direct_route`: the helper's own sockets leave directly, ahead of user routing.
    public static void EnsureProcessDirectRoute(JsonObject payload, string executable)
    {
        var rules = SingboxContracts.EnsureArray(SingboxContracts.EnsureObject(payload, "route"), "rules");
        JsonObject NewRule() => new() { ["process_path"] = new JsonArray((JsonNode?)executable), ["outbound"] = "direct" };
        for (int i = 0; i < rules.Count; i++)
            if (rules[i] is JsonObject r && r["process_path"] is JsonArray pp && pp.Any(x => x?.ToString() == executable)) { rules[i] = NewRule(); return; }
        rules.Insert(0, NewRule());
    }

    static JsonObject Identity(PlanNode node) => new()
    {
        ["ref"] = node.Id.Length > 0 ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(node.Id))).ToLowerInvariant()[..12] : "unknown",
        ["name"] = SafeField(node.Name, "без имени", 160), ["protocol"] = SafeField(node.Scheme, "unknown", 40),
    };
    // TODO(M2): `redact_runtime_log` (diagnostics/runtime_logging.py) hides addresses embedded in names; until it is ported the label is only whitespace-collapsed.
    static string SafeField(string value, string fallback, int limit) { var clean = string.Join(" ", (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); if (clean.Length > limit) clean = clean[..limit]; return clean.Length > 0 ? clean : fallback; }

    static readonly string[] AmneziaEndpointFields = { "address", "private_key", "mtu", "listen_port", "peers", "amnezia" };
    static readonly HashSet<string> AmneziaMetadata = new() { "type", "tag", "_dns" };

    /// `_plan_amnezia_sidecar_runtime`: the official Amnezia device behind a loopback SOCKS5 relay, DNS hijacked through a direct inbound.
    static JsonObject PlanAmneziaSidecar(SingboxDocument doc, JsonObject runtime, int proxyIndex, PlanNode node, ProxyPortSelection sel, int clash, IPlanEnvironment env, string sourcePath, string transportTag = "proxy", bool usedSelectedNode = true)
    {
        var raw = (JsonObject)node.Outbound.DeepClone();
        if (raw["system"] is JsonValue sv && sv.TryGetValue<bool>(out var sb) && !sb) raw.Remove("system");
        var unsupported = raw.Select(kv => kv.Key).Where(k => !AmneziaEndpointFields.Contains(k) && !AmneziaMetadata.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (unsupported.Count > 0) throw new ArgumentException("Amnezia client relay does not support endpoint fields: " + string.Join(", ", unsupported));
        var endpoint = new JsonObject(); foreach (var key in AmneziaEndpointFields) if (raw[key] is { } v) endpoint[key] = v.DeepClone();
        if (!endpoint.ContainsKey("mtu")) endpoint["mtu"] = 1280;
        int relayPort = env.FindFreePort(11819);
        int dnsPort = env.FindFreePort(11829); if (dnsPort == relayPort) dnsPort = env.FindFreePort(dnsPort + 1);
        var (user, password) = env.LoopbackCredentials("amnezia-relay", 32);
        const string dnsTag = "__app_amnezia_dns";
        if (runtime["inbounds"] is JsonArray existing && existing.Any(i => i is JsonObject o && o["tag"]?.ToString() == dnsTag)) throw new ArgumentException("Reserved Amnezia DNS inbound tag is already in use");
        SingboxContracts.EnsureArray(runtime, "inbounds").Add(new JsonObject { ["type"] = "direct", ["tag"] = dnsTag, ["listen"] = ProxyHost, ["listen_port"] = dnsPort, ["network"] = "tcp" });
        ((JsonArray)runtime["outbounds"]!)[proxyIndex] = new JsonObject { ["type"] = "socks", ["tag"] = transportTag, ["server"] = ProxyHost, ["server_port"] = relayPort, ["version"] = "5", ["username"] = user, ["password"] = password, ["inet4_bind_address"] = ProxyHost };
        // Physical binding belongs to the relay's mandatory socket contract: no second direct-routing rule.
        SingboxContracts.EnsureArray(SingboxContracts.EnsureObject(runtime, "route"), "rules").Insert(0, new JsonObject { ["inbound"] = new JsonArray((JsonNode?)dnsTag), ["action"] = "hijack-dns" });
        DnsContract.Validate(runtime);
        var plan = NewPlan("amnezia_sidecar", doc, sourcePath, runtime, transportTag == "proxy", usedSelectedNode, sel, clash);
        plan["amnezia_sidecar"] = new JsonObject
        {
            ["relay_port"] = relayPort, ["relay_username"] = user, ["relay_password"] = password, ["context"] = Identity(node),
            ["config"] = new JsonObject { ["endpoint"] = endpoint, ["listen"] = $"{ProxyHost}:{relayPort}", ["dns_address"] = $"{ProxyHost}:{dnsPort}", ["username"] = user, ["password"] = password },
        };
        return plan;
    }

    static JsonObject PlanHysteriaSidecar(SingboxDocument doc, JsonObject runtime, int proxyIndex, PlanNode node, ProxyPortSelection sel, int clash, IPlanEnvironment env, string sourcePath)
    {
        var rawLink = (node.Link ?? "").Trim(); var scheme = rawLink.Contains(':') ? rawLink[..rawLink.IndexOf(':')].ToLowerInvariant() : rawLink.ToLowerInvariant();
        if (scheme is not ("hy2" or "hysteria2")) throw new ArgumentException("Hysteria2 можно запустить через официальное ядро только из исходной ссылки hy2:// или hysteria2://. Импортируйте сервер ссылкой.");
        // TODO(M2): `classify_hysteria_uri` (capability check) rejects links the runtime cannot run; the real links are valid, so it is not ported yet.
        int relayPort; try { relayPort = env.FindFreePort(HysteriaSidecarRelayPort); } catch (InvalidOperationException) { throw new ArgumentException("Не удалось подобрать свободный локальный TCP-порт для Hysteria2."); }
        var (user, password) = env.LoopbackCredentials("hysteria", 24);
        var outbounds = SingboxContracts.EnsureArray(runtime, "outbounds");
        outbounds[proxyIndex] = new JsonObject { ["type"] = "socks", ["tag"] = "proxy", ["server"] = ProxyHost, ["server_port"] = relayPort, ["username"] = user, ["password"] = password, ["inet4_bind_address"] = ProxyHost };
        EnsureProcessDirectRoute(runtime, env.Path("HYSTERIA_PATH_DEFAULT"));
        DnsContract.Validate(runtime);
        var plan = NewPlan("hysteria_sidecar", doc, sourcePath, runtime, true, true, sel, clash);
        plan["hysteria_sidecar"] = new JsonObject
        {
            ["relay_port"] = relayPort, ["relay_username"] = user, ["relay_password"] = password,
            ["config"] = HysteriaConfig.BuildUriClientConfig(rawLink, node.Outbound, ProxyHost, relayPort, user, password), ["context"] = Identity(node),
        };
        return plan;
    }
}

/// Port of `_ensure_default_domain_resolver` and `_validate_runtime_dns_contract`.
public static class DnsContract
{
    static string Tag(JsonNode? v) => v switch { JsonValue s when s.TryGetValue<string>(out var t) => t.Trim(), JsonObject o => (o["server"]?.ToString() ?? "").Trim(), _ => "" };

    public static void EnsureDefaultDomainResolver(JsonObject payload)
    {
        var tags = new List<string>();
        if (payload["dns"] is JsonObject dns && dns["servers"] is JsonArray servers)
            foreach (var s in servers) if (s is JsonObject so) { var t = (so["tag"]?.ToString() ?? "").Trim(); if (t.Length > 0 && !tags.Contains(t)) tags.Add(t); }
        if (tags.Count == 0) return;
        var route = payload["route"] as JsonObject; if (route is null) { route = new JsonObject(); payload["route"] = route; }
        var current = Tag(route["default_domain_resolver"]); if (current.Length > 0 && tags.Contains(current)) return;
        route["default_domain_resolver"] = new[] { "proxy-dns", "bootstrap-dns" }.FirstOrDefault(t => tags.Contains(t)) ?? tags[0];
    }

    public static void Validate(JsonObject payload)
    {
        EnsureDefaultDomainResolver(payload);
        var serverTags = new HashSet<string>();
        if (payload["dns"] is JsonObject dns0 && dns0["servers"] is JsonArray servers) foreach (var s in servers) if (s is JsonObject so) { var t = (so["tag"]?.ToString() ?? "").Trim(); if (t.Length > 0) serverTags.Add(t); }
        var missing = new List<string>();
        void Require(string tag, string owner) { if (tag.Length == 0 || serverTags.Contains(tag)) return; missing.Add($"{owner} -> {tag}"); }
        if (payload["route"] is JsonObject route) Require(Tag(route["default_domain_resolver"]), "route.default_domain_resolver");
        if (payload["dns"] is JsonObject dns)
        {
            Require(Tag(dns["final"]), "dns.final");
            if (dns["rules"] is JsonArray rules) for (int i = 0; i < rules.Count; i++) if (rules[i] is JsonObject r) Require(Tag(r["server"]), $"dns.rules[{i}].server");
        }
        if (payload["outbounds"] is JsonArray obs) for (int i = 0; i < obs.Count; i++) if (obs[i] is JsonObject o) Require(Tag(o["domain_resolver"]), $"outbounds[{i}].domain_resolver");
        if (payload["endpoints"] is JsonArray eps) for (int i = 0; i < eps.Count; i++) if (eps[i] is JsonObject o) Require(Tag(o["domain_resolver"]), $"endpoints[{i}].domain_resolver");
        if (missing.Count == 0) return;
        throw new ArgumentException("В sing-box конфиге отсутствует DNS-сервер с нужным tag. Проверьте раздел dns.servers: " + string.Join("; ", missing.Distinct()) + ". Обычно для стандартного шаблона должны существовать теги `bootstrap-dns` и `proxy-dns`.");
    }
}
