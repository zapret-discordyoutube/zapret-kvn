using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Domain;
using Kvn.Import;
namespace Kvn.Runtime;

/// What the planner needs to know about the selected server. The id is only used for a log label (hashed), never as an address.
public sealed record PlanNode(string Id, string Name, string Scheme, string Server, int Port, string Link, JsonObject Outbound)
{
    public ProtocolCore Core => ProtocolOwner.Of(new NodeInfo(Scheme, Outbound["protocol"]?.GetValue<string>(), Outbound["type"]?.GetValue<string>(), (Outbound["streamSettings"] as JsonObject)?["security"]?.ToString()));
    public static PlanNode From(ImportedNode n, string id) => new(id, n.Name, n.Scheme, n.Server, n.Port, n.Link, n.Outbound);
}

/// Port of the planning half of `engines/singbox/runtime_planner.py`. A pure function of (template, node, environment): no sockets, no
/// randomness, no clock. Cores are ported one by one, each proven against the recorded Python plans; the rest throw NotPortedException.
public static class RuntimePlanner
{
    public const int HysteriaSidecarRelayPort = 11809;
    public const string ProxyHost = "127.0.0.1";

    /// `shareLan`: the local SOCKS/HTTP ports listen on all addresses (devices of the home network use them), otherwise on loopback only.
    /// `ipv6First`: the VPN server is dialled over IPv6 first when the network has it (the cores race the families themselves).
    public static JsonObject PlanTun(SingboxDocument doc, PlanNode? node, IPlanEnvironment env, string sourcePath, IReadOnlyList<PlanNode>? pool = null, bool shareLan = false, bool ipv6First = false, string? strictFamily = null, bool appsIpv4Only = true)
    {
        var (runtime, sel, clash) = SingboxContracts.ApplyForTun(doc, env, shareLan); ApplyAppsFamily(runtime, appsIpv4Only);
        var plan = Ipv6Refusal.Apply(PlanRuntimeOutbound(doc, runtime, node, sel, clash, env, sourcePath, pool, ipv6First, strictFamily), appsIpv4Only); return shareLan && env.GuardOpenPorts ? SingboxContracts.GuardOpenPorts(plan) : plan;
    }

    public static JsonObject PlanProxy(SingboxDocument doc, PlanNode? node, IPlanEnvironment env, string sourcePath, IReadOnlyList<PlanNode>? pool = null, bool ipv6First = false, string? strictFamily = null, bool appsIpv4Only = true, bool shareLan = false)
    {
        var (runtime, sel, clash) = SingboxContracts.ApplyForProxy(doc, env, shareLan); ApplyAppsFamily(runtime, appsIpv4Only);
        var plan = Ipv6Refusal.Apply(PlanRuntimeOutbound(doc, runtime, node, sel, clash, env, sourcePath, pool, ipv6First, strictFamily), appsIpv4Only); return shareLan && env.GuardOpenPorts ? SingboxContracts.GuardOpenPorts(plan) : plan;
    }

    /// «Только IPv4 для приложений» (on by default): what the programs are told. The template carries it as the DNS strategy `ipv4_only` (no AAAA answers), so ON leaves the template exactly as it is. OFF only takes that strategy out
    /// (the tunnel already has both families), so the programs may choose IPv6; it never adds anything the template does not have, and a strategy the person wrote himself stays.
    static void ApplyAppsFamily(JsonObject runtime, bool appsIpv4Only)
    {
        if (appsIpv4Only) return;
        if (runtime["dns"] is JsonObject dns && string.Equals(dns["strategy"]?.ToString(), "ipv4_only", StringComparison.OrdinalIgnoreCase)) { DnsRuleStrategy.KeepServicesIpv4Only(dns); dns.Remove("strategy"); }
    }

    static JsonObject NewPlan(string outcome, SingboxDocument doc, string sourcePath, JsonObject runtime, bool hasProxy, bool used, ProxyPortSelection sel, int clash)
    {
        var plan = new JsonObject
    {
        ["outcome"] = outcome, ["source_path"] = sourcePath, ["text_hash"] = doc.TextHash, ["singbox_config"] = runtime, ["has_proxy_outbound"] = hasProxy, ["used_selected_node"] = used,
        ["xray_sidecar"] = null, ["hysteria_sidecar"] = null, ["amnezia_sidecar"] = null, ["naive_sidecar"] = null,
        ["requested_socks_port"] = sel.RequestedSocksPort, ["requested_http_port"] = sel.RequestedHttpPort, ["socks_port"] = sel.SocksPort, ["http_port"] = sel.HttpPort, ["clash_api_port"] = clash,
        ["selector_tags"] = null, ["provider_payload"] = null, ["selected_outbound_tag"] = "", ["hybrid_relay_selector_tags"] = new JsonArray(), ["hybrid_relay_selected_tag"] = "",
        ["slot_plans"] = new JsonArray(), ["warp_entry"] = null, ["warp_udp_relays"] = new JsonArray(), ["warp_entry_millis"] = 0,
    };
        if (sel.InternalSocksPort > 0) { plan["internal_socks_port"] = sel.InternalSocksPort; plan["internal_http_port"] = sel.InternalHttpPort; }
        if (sel.PhonesPort > 0) plan["phones_port"] = sel.PhonesPort;   // only while phones use this PC (owner 2026-12-17)   // only with a password on the local ports: the plan is otherwise byte for byte what it was
        if (sel.DevicesPort > 0) plan["devices_port"] = sel.DevicesPort;
        return plan;
    }

    static int? FindProxyOutboundIndex(JsonNode? outbounds)
    {
        if (outbounds is not JsonArray a) return null;
        for (int i = 0; i < a.Count; i++) if (a[i] is JsonObject o && (o["tag"]?.ToString() ?? "") == "proxy") return i;
        return null;
    }

    static JsonObject PlanRuntimeOutbound(SingboxDocument doc, JsonObject runtime, PlanNode? node, ProxyPortSelection sel, int clash, IPlanEnvironment env, string sourcePath, IReadOnlyList<PlanNode>? pool, bool ipv6First = false, string? strictFamily = null)
    {
        var outbounds = runtime["outbounds"] as JsonArray;
        if (outbounds != null && outbounds.Any(i => i is JsonObject o && o["type"]?.ToString() == "wireguard")) throw new ArgumentException("WireGuard в outbounds устарел; используйте клиентский endpoint в endpoints. Возврат к native WG отключён.");
        var proxyIndex = FindProxyOutboundIndex(outbounds);
        if (runtime["endpoints"] is JsonArray eps && eps.Where(i => i is JsonObject o && o["type"]?.ToString() == "wireguard").ToList() is { Count: > 0 } wg)
            return PlanRawWireGuardEndpoint(doc, runtime, outbounds, proxyIndex, wg, sel, clash, env, sourcePath);
        if (proxyIndex is null) { DnsContract.Validate(runtime); return NewPlan("native_singbox", doc, sourcePath, runtime, false, false, sel, clash); }
        if (node is null) throw new ArgumentException("В конфиге есть outbound tag `proxy`. Выберите сервер для запуска sing-box.");
        return node.Core switch
        {
            ProtocolCore.Hysteria => PlanHysteriaSidecar(doc, runtime, proxyIndex.Value, node, sel, clash, env, sourcePath),
            ProtocolCore.Amnezia => PlanAmneziaSidecar(doc, runtime, proxyIndex.Value, node, sel, clash, env, sourcePath),
            ProtocolCore.Xray => PlanHybrid(doc, runtime, proxyIndex.Value, node, sel, clash, env, sourcePath, pool, ipv6First, strictFamily),
            ProtocolCore.Naive => PlanNaiveSidecar(doc, runtime, proxyIndex.Value, node, sel, clash, env, sourcePath),
            _ => PlanNativeSingbox(doc, runtime, proxyIndex.Value, node, sel, clash, env, sourcePath, ipv6First, pool, strictFamily),
        };
    }

    public const int NaiveSidecarRelayPort = 11810;

    /// A WireGuard/AWG endpoint written in the user's own template: the official Amnezia client carries it, the `direct` outbound under its tag only names the transport.
    static JsonObject PlanRawWireGuardEndpoint(SingboxDocument doc, JsonObject runtime, JsonArray? outbounds, int? proxyIndex, List<JsonNode?> endpoints, ProxyPortSelection sel, int clash, IPlanEnvironment env, string sourcePath)
    {
        if (endpoints.Count != 1 || proxyIndex is not null) throw new ArgumentException("Официальный WG/AWG runtime поддерживает один клиентский endpoint без второго selected-node proxy. Разделите endpoints на профили.");
        var raw = (JsonObject)endpoints[0]!; var tag = raw["tag"]?.ToString() ?? "";
        if (tag.Length == 0) throw new ArgumentException("WG/AWG endpoint требует непустой tag.");
        if (outbounds != null && outbounds.Any(i => i is JsonObject o && o["tag"]?.ToString() == tag)) throw new ArgumentException("WG/AWG endpoint tag конфликтует с outbound.");
        var peer = raw["peers"] is JsonArray pa && pa.Count > 0 && pa[0] is JsonObject po ? po : new JsonObject();
        var rawNode = new PlanNode("raw-wg-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw.ToJsonString()))).ToLowerInvariant(), tag, raw["amnezia"] is JsonObject am && am.Count > 0 ? "awg" : "wireguard", peer["address"]?.ToString() ?? "", peer["port"] is JsonValue pv && pv.TryGetValue<int>(out var pn) ? pn : 0, "", raw);
        var endpointsArray = (JsonArray)runtime["endpoints"]!; endpointsArray.Remove(raw);
        if (endpointsArray.Count == 0) runtime.Remove("endpoints");
        var list = SingboxContracts.EnsureArray(runtime, "outbounds"); list.Add(new JsonObject { ["type"] = "direct", ["tag"] = tag });
        return PlanAmneziaSidecar(doc, runtime, list.Count - 1, rawNode, sel, clash, env, sourcePath, tag, false);
    }

    /// The protocols sing-box itself owns: the selected node becomes the `proxy` outbound; a domain server resolves through the bootstrap resolver and leaves directly.
    public const string ProviderTag = "__app_nodes", OutboundPrefix = "node_";
    static string SingboxOutboundTag(string nodeId) => OutboundPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nodeId))).ToLowerInvariant()[..20];

    static JsonObject PlanNativeSingbox(SingboxDocument doc, JsonObject runtime, int proxyIndex, PlanNode node, ProxyPortSelection sel, int clash, IPlanEnvironment env, string sourcePath, bool ipv6First = false, IReadOnlyList<PlanNode>? pool = null, string? strictFamily = null)
    {
        var native = SingboxOutbound.Build(node, "proxy");
        // The servers of the pool that sing-box itself owns go to a provider file (`__app_nodes`): `proxy` becomes a selector over it, and another server of the pool is one Clash API `select`, no restart.
        var selectorTags = new JsonObject(); var providerOutbounds = new JsonArray();
        foreach (var pooled in pool ?? Array.Empty<PlanNode>())
        {
            if (SingboxOutbound.IsEndpoint(pooled.Outbound) || pooled.Core != ProtocolCore.SingBox) continue;
            var tag = SingboxOutboundTag(pooled.Id); JsonObject pooledOutbound;
            try { pooledOutbound = SingboxOutbound.Build(pooled, tag); } catch (ArgumentException) { continue; }
            selectorTags[pooled.Id] = $"{ProviderTag}/{tag}"; providerOutbounds.Add(pooledOutbound);
            EnsureProxyServerBootstrapContract(runtime, pooledOutbound, pooled.Server, ipv6First, env, strictFamily);
        }
        if (selectorTags.ContainsKey(node.Id) && providerOutbounds.Count > 0)
        {
            // Provider members are registered after selector construction, so startup uses an inert local target and the session pins the selected provider member through the Clash API before exposing TUN or the system proxy.
            ((JsonArray)runtime["outbounds"]!)[proxyIndex] = new JsonObject { ["type"] = "selector", ["tag"] = "proxy", ["outbounds"] = new JsonArray((JsonNode?)"direct"), ["providers"] = new JsonArray((JsonNode?)ProviderTag), ["default"] = "direct", ["interrupt_exist_connections"] = true };
            ReplaceOrAppendTagged(SingboxContracts.EnsureArray(runtime, "providers"), ProviderTag, new JsonObject { ["type"] = "local", ["tag"] = ProviderTag, ["path"] = env.Path("SINGBOX_PROVIDER_FILE") });
            DnsContract.Validate(runtime);
            var pooledPlan = NewPlan("native_singbox", doc, sourcePath, runtime, true, true, sel, clash);
            pooledPlan["selector_tags"] = selectorTags; pooledPlan["provider_payload"] = new JsonObject { ["outbounds"] = providerOutbounds }; pooledPlan["selected_outbound_tag"] = selectorTags[node.Id]!.ToString();
            return pooledPlan;
        }
        ((JsonArray)runtime["outbounds"]!)[proxyIndex] = native;
        EnsureProxyServerBootstrapContract(runtime, native, node.Server, ipv6First, env, strictFamily);
        DnsContract.Validate(runtime);
        return NewPlan("native_singbox", doc, sourcePath, runtime, true, true, sel, clash);
    }

    public static void EnsureProxyServerBootstrapContract(JsonObject payload, JsonObject proxyOutbound, string preferredServer, bool ipv6First, IPlanEnvironment env, string? strictFamily = null)
    {
        var server = (string.IsNullOrEmpty(preferredServer) ? proxyOutbound["server"]?.ToString() ?? "" : preferredServer).Trim(); bool endpoint = false;
        if (server.Length == 0 && proxyOutbound["peers"] is JsonArray peers && peers.Count > 0 && peers[0] is JsonObject p0) { server = (p0["address"]?.ToString() ?? "").Trim(); endpoint = true; }
        if (server.Length == 0 || XrayOutbound.LooksLikeIp(server, out _)) return;
        // A domain proxy server must resolve through bootstrap-dns, or proxy-dns could recurse into the proxy outbound before the tunnel is ready.
        var resolver = ServerBootstrapResolver(payload, server, env);
        // `strictFamily` ("ipv4_only" / "ipv6_only"): the owner's «only IPv4» / «only IPv6» choice — the core may use no other family for the server's name, so a failure is the failure of THAT family and never hidden by a fallback.
        if (strictFamily is not null && !endpoint) proxyOutbound["domain_resolver"] = new JsonObject { ["server"] = resolver, ["strategy"] = strictFamily };
        else if (ipv6First && !endpoint) proxyOutbound["domain_resolver"] = new JsonObject { ["server"] = resolver, ["strategy"] = "prefer_ipv6" }; else proxyOutbound["domain_resolver"] = resolver;
        var rules = SingboxContracts.EnsureArray(SingboxContracts.EnsureObject(payload, "route"), "rules");
        var direct = new JsonObject { ["domain"] = Arr(server), ["action"] = "route", ["outbound"] = "direct" };
        for (int i = 0; i < rules.Count; i++)
            if (rules[i] is JsonObject r && r["domain"] is JsonArray d && d.Any(x => x?.ToString() == server)) { rules[i] = direct; return; }
        int insertAt = 0;
        for (int i = 0; i < rules.Count; i++)
        {
            if (rules[i] is not JsonObject r) continue;
            if (r["action"]?.ToString() == "sniff" || r["protocol"]?.ToString() == "dns") { insertAt = i + 1; continue; }
            break;
        }
        rules.Insert(insertAt, direct);
    }

    /// A NaiveProxy key (owner decision 2026-11-27): the stock naive client is the only owner of the protocol and starts from the original key line;
    /// sing-box keeps routing, DNS and TUN and dials naive's loopback SOCKS5 port as the node's `proxy` outbound.
    static JsonObject PlanNaiveSidecar(SingboxDocument doc, JsonObject runtime, int proxyIndex, PlanNode node, ProxyPortSelection sel, int clash, IPlanEnvironment env, string sourcePath)
    {
        NaiveKey key;
        try { key = NaiveKey.Parse((node.Link ?? "").Trim()); }
        catch (NaiveKeyException e) { throw new ArgumentException("NaiveProxy запускается только из исходного ключа naive+https://. Импортируйте ключ заново. " + e.Message); }
        int relayPort; try { relayPort = env.FindFreePort(NaiveSidecarRelayPort, null, Taken(sel, clash), true); } catch (InvalidOperationException) { throw new ArgumentException("Не удалось подобрать свободный локальный TCP-порт для NaiveProxy."); }
        var (user, password) = env.LoopbackCredentials("naive", 24);
        ((JsonArray)SingboxContracts.EnsureArray(runtime, "outbounds"))[proxyIndex] = new JsonObject { ["type"] = "socks", ["tag"] = "proxy", ["server"] = ProxyHost, ["server_port"] = relayPort, ["username"] = user, ["password"] = password, ["inet4_bind_address"] = ProxyHost };
        EnsureProcessDirectRoute(runtime, env.Path("NAIVE_PATH_DEFAULT"));
        DnsContract.Validate(runtime);
        var plan = NewPlan("naive_sidecar", doc, sourcePath, runtime, true, true, sel, clash);
        plan["naive_sidecar"] = new JsonObject
        {
            ["relay_port"] = relayPort, ["relay_username"] = user, ["relay_password"] = password, ["config"] = key.HelperConfig(relayPort, user, password),
            ["context"] = Identity(node), ["server_host"] = key.Host, ["secrets"] = Arr(key.Secrets()),
        };
        return plan;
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

    public const int SingboxXrayRelayPort = 11808, SsProtectPortStart = 19200, SsProtectPortEnd = 19300;
    public const string SsProtectMethod = "chacha20-ietf-poly1305", ProtectInboundTag = "__app_hybrid_protect_in", RelayInboundTag = "__app_hybrid_relay_in", ProtectOutboundTag = "__app_hybrid_protect_out";
    public static readonly string[] HybridRelayTags = { "__app_hybrid_relay_a", "__app_hybrid_relay_b" };
    const string BootstrapLkgTag = "app-bootstrap-lkg", NodeBootstrapTag = "app-node-bootstrap", TrustedBootstrapTag = "direct-doh";

    static void ReplaceOrAppendTagged(JsonArray items, string tag, JsonObject payload)
    {
        for (int i = 0; i < items.Count; i++) if (items[i] is JsonObject o && (o["tag"]?.ToString() ?? "") == tag) { items[i] = payload; return; }
        items.Add(payload);
    }
    /// Every local port this plan has already given to a listener: the proxy ports, the Clash API and what the caller adds. Each choice of a port is a separate «is it free» test with nothing held in between, so a role must name what the others took.
    /// Found on a tester's PC 2026-12-02: with 19085..19179 unusable (a Windows/Hyper-V reserved block) the Clash API and the Xray sidecar API both took the first usable port, 19180; Xray bound it first and sing-box died with «Only one usage of each socket address».
    static ISet<int> Taken(ProxyPortSelection sel, int clash, params int[] more) { var taken = new HashSet<int> { sel.SocksPort, sel.HttpPort }; if (clash > 0) taken.Add(clash); foreach (var m in more) taken.Add(m); return taken; }

    static JsonArray Arr(params string[] v) => new(v.Select(x => (JsonNode?)x).ToArray());

    /// `_plan_hybrid_runtime`: VLESS/VMess/Trojan on the native Xray core behind two loopback relays, dialled through a protect inbound.
    static JsonObject PlanHybrid(SingboxDocument doc, JsonObject runtime, int proxyIndex, PlanNode node, ProxyPortSelection sel, int clash, IPlanEnvironment env, string sourcePath, IReadOnlyList<PlanNode>? pool, bool ipv6First = false, string? strictFamily = null)
    {
        int relayPort, protectPort, apiPort;
        try
        {
            relayPort = env.FindFreePort(SingboxXrayRelayPort, null, Taken(sel, clash), true);
            protectPort = env.FindFreePort(SsProtectPortStart, Enumerable.Range(SsProtectPortStart, SsProtectPortEnd - SsProtectPortStart), Taken(sel, clash, relayPort), true);
            apiPort = env.FindFreePort(19085, null, Taken(sel, clash, relayPort, protectPort), true);
        }
        catch (InvalidOperationException) { throw new ArgumentException("Не удалось подобрать свободные локальные TCP-порты для гибридного режима sing-box + Xray."); }
        var protectPassword = env.LoopbackCredentials("protect", 24).Password;
        var (user, password) = env.LoopbackCredentials("sidecar", 24);
        var outbounds = SingboxContracts.EnsureArray(runtime, "outbounds");
        outbounds[proxyIndex] = new JsonObject { ["type"] = "selector", ["tag"] = "proxy", ["outbounds"] = Arr(HybridRelayTags), ["default"] = HybridRelayTags[0], ["interrupt_exist_connections"] = true };
        foreach (var tag in HybridRelayTags)
            ReplaceOrAppendTagged(outbounds, tag, new JsonObject { ["type"] = "socks", ["server"] = ProxyHost, ["server_port"] = relayPort, ["username"] = user, ["password"] = password, ["inet4_bind_address"] = ProxyHost, ["tag"] = tag });
        ReplaceOrAppendTagged(SingboxContracts.EnsureArray(runtime, "inbounds"), ProtectInboundTag, new JsonObject { ["type"] = "shadowsocks", ["tag"] = ProtectInboundTag, ["listen"] = ProxyHost, ["listen_port"] = protectPort, ["method"] = SsProtectMethod, ["password"] = protectPassword });
        EnsureHybridProtectRoute(runtime);
        EnsureHybridServerBootstrap(runtime, new[] { node.Server }.Concat((pool ?? Array.Empty<PlanNode>()).Select(p => p.Server)), ipv6First, env, strictFamily);
        DnsContract.Validate(runtime);
        var (sidecarConfig, tags, desyncTargets) = BuildXraySidecarConfig(node, pool, apiPort, relayPort, user, password, protectPort, protectPassword);
        EnsureHybridDesyncRoutes(runtime, desyncTargets, env);
        var plan = NewPlan("hybrid_xray_sidecar", doc, sourcePath, runtime, true, true, sel, clash);
        var tagObj = new JsonObject(); foreach (var (k, v) in tags) tagObj[k] = v;
        plan["xray_sidecar"] = new JsonObject
        {
            ["relay_port"] = relayPort, ["relay_username"] = user, ["relay_password"] = password, ["protect_port"] = protectPort, ["protect_password"] = protectPassword,
            ["config"] = sidecarConfig, ["api_port"] = apiPort, ["outbound_pool_tags"] = tagObj.DeepClone(),
        };
        plan["selector_tags"] = tagObj; plan["selected_outbound_tag"] = tags[node.Id];
        plan["hybrid_relay_selector_tags"] = Arr(HybridRelayTags); plan["hybrid_relay_selected_tag"] = HybridRelayTags[0];
        return plan;
    }

    static (JsonObject config, Dictionary<string, string> tags, List<(List<string>, JsonObject)> desync) BuildXraySidecarConfig(PlanNode node, IReadOnlyList<PlanNode>? poolNodes, int apiPort, int relayPort, string relayUser, string relayPassword, int protectPort, string protectPassword)
    {
        if (node.Outbound.Count == 0) throw new ArgumentException("Выбранный сервер не содержит outbound JSON для xray sidecar.");
        if ((node.Outbound["protocol"]?.ToString() ?? "").Trim().Length == 0) throw new ArgumentException("Выбранный сервер не содержит protocol для xray sidecar.");
        var pool = XrayOutboundPool.Build(poolNodes is { Count: > 0 } ? poolNodes : new[] { node });
        if (!pool.Contains(node.Id))
        {
            var reason = pool.Excluded.GetValueOrDefault(node.Id) ?? XrayOutbound.Incompatibility(node.Outbound);
            throw new ArgumentException(reason.Length > 0 ? $"Выбранный сервер не подходит для текущего Xray: {reason}." : "Выбранный сервер нельзя добавить в Xray sidecar pool.");
        }
        var proxyOutbounds = pool.Outbounds(); var desync = new List<(List<string>, JsonObject)>();
        foreach (var po in proxyOutbounds)
        {
            var plan = Desync.Take(po); if (plan is not null) desync.Add((Desync.ServerHosts(po), plan));
            if (po["streamSettings"] is not JsonObject stream) { stream = new JsonObject(); po["streamSettings"] = stream; }
            if (stream["sockopt"] is not JsonObject sockopt) { sockopt = new JsonObject(); stream["sockopt"] = sockopt; }
            sockopt["dialerProxy"] = ProtectOutboundTag;
        }
        var outbounds = new JsonArray(); foreach (var po in proxyOutbounds) outbounds.Add(po);
        outbounds.Add(new JsonObject { ["tag"] = ProtectOutboundTag, ["protocol"] = "shadowsocks", ["settings"] = new JsonObject { ["address"] = ProxyHost, ["port"] = protectPort, ["method"] = SsProtectMethod, ["password"] = protectPassword } });
        outbounds.Add(new JsonObject { ["tag"] = "__app_sidecar_api", ["protocol"] = "freedom", ["settings"] = new JsonObject() });
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning" },
            ["inbounds"] = new JsonArray(
                new JsonObject { ["tag"] = RelayInboundTag, ["protocol"] = "socks", ["listen"] = ProxyHost, ["port"] = relayPort, ["settings"] = new JsonObject { ["auth"] = "password", ["accounts"] = new JsonArray(new JsonObject { ["user"] = relayUser, ["pass"] = relayPassword }), ["udp"] = true }, ["sniffing"] = new JsonObject { ["enabled"] = true, ["destOverride"] = Arr("http", "tls", "quic"), ["routeOnly"] = true } },
                new JsonObject { ["tag"] = "__app_sidecar_api_in", ["protocol"] = "dokodemo-door", ["listen"] = ProxyHost, ["port"] = apiPort, ["settings"] = new JsonObject { ["address"] = ProxyHost } }),
            ["outbounds"] = outbounds,
            ["api"] = new JsonObject { ["tag"] = "__app_sidecar_api", ["services"] = Arr("RoutingService", "HandlerService") },
            ["routing"] = new JsonObject { ["domainStrategy"] = "AsIs", ["rules"] = new JsonArray(
                new JsonObject { ["type"] = "field", ["inboundTag"] = Arr(RelayInboundTag), ["outboundTag"] = "proxy" },
                new JsonObject { ["type"] = "field", ["inboundTag"] = Arr("__app_sidecar_api_in"), ["outboundTag"] = "__app_sidecar_api" }) },
        };
        XrayOutboundPool.EnsureControlPlane(config);
        return (config, new Dictionary<string, string>(pool.Tags), desync);
    }

    static int ProtectRuleIndex(JsonArray rules)
    {
        for (int i = 0; i < rules.Count; i++) if (rules[i] is JsonObject r && r["inbound"] is JsonArray ib && ib.Count == 1 && ib[0]?.ToString() == ProtectInboundTag && r["outbound"]?.ToString() == "direct") return i;
        return 0;
    }

    static void EnsureHybridProtectRoute(JsonObject payload)
    {
        var rules = SingboxContracts.EnsureArray(SingboxContracts.EnsureObject(payload, "route"), "rules");
        var protectRule = new JsonObject { ["inbound"] = Arr(ProtectInboundTag), ["outbound"] = "direct" };
        for (int i = 0; i < rules.Count; i++)
            if (rules[i] is JsonObject r && r["inbound"] is JsonArray ib && ib.Any(x => x?.ToString() == ProtectInboundTag)) { rules[i] = protectRule; return; }
        rules.Insert(0, protectRule);
    }

    static bool IsProtectOnly(JsonObject r) => r["inbound"] is JsonArray ib && ib.Count == 1 && ib[0]?.ToString() == ProtectInboundTag;

    static string ServerBootstrapResolver(JsonObject payload, string server, IPlanEnvironment env)
    {
        var cached = env.CachedAddresses(server);
        if (cached.Count == 0 || (payload["dns"] as JsonObject)?["servers"] is not JsonArray servers) return "bootstrap-dns";
        var tags = new HashSet<string>(servers.OfType<JsonObject>().Select(o => o["tag"]?.ToString() ?? ""));
        if (!tags.Contains(TrustedBootstrapTag)) return "bootstrap-dns";
        var lkg = servers.OfType<JsonObject>().FirstOrDefault(o => o["tag"]?.ToString() == BootstrapLkgTag);
        if (lkg is null) { lkg = new JsonObject { ["type"] = "hosts", ["tag"] = BootstrapLkgTag, ["predefined"] = new JsonObject() }; servers.Add(lkg); }
        var predefined = SingboxContracts.EnsureObject(lkg, "predefined"); predefined[server] = Arr(cached.ToArray());
        if (!tags.Contains(NodeBootstrapTag)) servers.Add(new JsonObject { ["type"] = "fallback", ["tag"] = NodeBootstrapTag, ["servers"] = Arr(TrustedBootstrapTag, BootstrapLkgTag), ["strategy"] = "sequential", ["timeout"] = "6s" });
        return NodeBootstrapTag;
    }

    static void EnsureHybridServerBootstrap(JsonObject payload, IEnumerable<string> servers, bool ipv6First, IPlanEnvironment env, string? strictFamily = null)
    {
        var rules = SingboxContracts.EnsureArray(SingboxContracts.EnsureObject(payload, "route"), "rules");
        for (int i = rules.Count - 1; i >= 0; i--) if (rules[i] is JsonObject r && r["action"]?.ToString() == "resolve" && IsProtectOnly(r)) rules.RemoveAt(i);
        var byResolver = new List<(string Resolver, List<string> Domains)>();
        foreach (var raw in servers)
        {
            var server = (raw ?? "").Trim(); if (server.Length == 0 || XrayOutbound.LooksLikeIp(server, out _) || byResolver.Any(b => b.Domains.Contains(server))) continue;
            var resolver = ServerBootstrapResolver(payload, server, env); var entry = byResolver.FindIndex(b => b.Resolver == resolver);
            if (entry < 0) byResolver.Add((resolver, new List<string> { server })); else byResolver[entry].Domains.Add(server);
        }
        var position = ProtectRuleIndex(rules); var generated = new List<JsonNode?>();
        foreach (var (resolver, domains) in byResolver)
        {
            // strict («only IPv4» / «only IPv6»): the name of the server is resolved to that family only, for TCP and for UDP alike
            if (strictFamily is not null) generated.Add(new JsonObject { ["inbound"] = Arr(ProtectInboundTag), ["network"] = Arr("tcp"), ["domain"] = Arr(domains.ToArray()), ["action"] = "resolve", ["server"] = resolver, ["strategy"] = strictFamily });
            else if (ipv6First) generated.Add(new JsonObject { ["inbound"] = Arr(ProtectInboundTag), ["network"] = Arr("tcp"), ["domain"] = Arr(domains.ToArray()), ["action"] = "resolve", ["server"] = resolver, ["strategy"] = "prefer_ipv6" });
            if (resolver == NodeBootstrapTag)
            {
                var rule = new JsonObject { ["inbound"] = Arr(ProtectInboundTag) }; if (ipv6First || strictFamily is not null) rule["network"] = Arr("udp");
                rule["domain"] = Arr(domains.ToArray()); rule["action"] = "resolve"; rule["server"] = NodeBootstrapTag; if (strictFamily is not null) rule["strategy"] = strictFamily; generated.Add(rule);
            }
        }
        for (int i = 0; i < generated.Count; i++) rules.Insert(position + i, generated[i]);
    }

    static void EnsureHybridDesyncRoutes(JsonObject payload, List<(List<string>, JsonObject)> targets, IPlanEnvironment env)
    {
        var rules = SingboxContracts.EnsureArray(SingboxContracts.EnsureObject(payload, "route"), "rules");
        for (int i = rules.Count - 1; i >= 0; i--) if (rules[i] is JsonObject r && r["action"]?.ToString() == "route-options" && IsProtectOnly(r) && (r.ContainsKey("kvn_desync") || r.ContainsKey("tls_spoof"))) rules.RemoveAt(i);
        var added = Desync.RouteRules(targets, ProtectInboundTag, env.CachedAddresses); if (added.Count == 0) return;
        var position = ProtectRuleIndex(rules); for (int i = 0; i < added.Count; i++) rules.Insert(position + i, added[i]);
    }

    static readonly string[] AmneziaEndpointFields = { "address", "private_key", "mtu", "listen_port", "peers", "amnezia" };
    static readonly HashSet<string> AmneziaMetadata = new() { "type", "tag", "_dns" };

    /// The server of a WireGuard/AmneziaWG row as the Amnezia helper takes it.
    static JsonObject AmneziaEndpoint(PlanNode node)
    {
        var raw = (JsonObject)node.Outbound.DeepClone();
        if (raw["system"] is JsonValue sv && sv.TryGetValue<bool>(out var sb) && !sb) raw.Remove("system");
        var unsupported = raw.Select(kv => kv.Key).Where(k => !AmneziaEndpointFields.Contains(k) && !AmneziaMetadata.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (unsupported.Count > 0) throw new ArgumentException("Amnezia client relay does not support endpoint fields: " + string.Join(", ", unsupported));
        var endpoint = new JsonObject(); foreach (var key in AmneziaEndpointFields) if (raw[key] is { } v) endpoint[key] = v.DeepClone();
        if (!endpoint.ContainsKey("mtu")) endpoint["mtu"] = 1280;
        WireGuardPrefixes.Complete(endpoint); WireGuardAllowedIps.Widen(endpoint);
        return endpoint;
    }

    /// The helper alone, for the check whether the person's own server answers again (`ConnectionSession.CheckAmneziaAsync`): the same server and the same loopback relay as in a connection, no sing-box beside it, so it can be asked for addresses only, not for names.
    public static JsonObject AmneziaCheck(PlanNode node, int relayPort, int dnsPort, string user, string password) => new()
    {
        ["relay_port"] = relayPort, ["relay_username"] = user, ["relay_password"] = password, ["context"] = Identity(node),
        ["config"] = new JsonObject { ["endpoint"] = AmneziaEndpoint(node), ["listen"] = $"{ProxyHost}:{relayPort}", ["dns_address"] = $"{ProxyHost}:{dnsPort}", ["username"] = user, ["password"] = password },
    };

    /// `_plan_amnezia_sidecar_runtime`: the official Amnezia device behind a loopback SOCKS5 relay, DNS hijacked through a direct inbound.
    static JsonObject PlanAmneziaSidecar(SingboxDocument doc, JsonObject runtime, int proxyIndex, PlanNode node, ProxyPortSelection sel, int clash, IPlanEnvironment env, string sourcePath, string transportTag = "proxy", bool usedSelectedNode = true)
    {
        var endpoint = AmneziaEndpoint(node);
        int relayPort = env.FindFreePort(11819, null, Taken(sel, clash), true);
        int dnsPort = env.FindFreePort(11829, null, Taken(sel, clash, relayPort), true);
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
        int relayPort; try { relayPort = env.FindFreePort(HysteriaSidecarRelayPort, null, Taken(sel, clash), true); } catch (InvalidOperationException) { throw new ArgumentException("Не удалось подобрать свободный локальный TCP-порт для Hysteria2."); }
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

/// Public IPv6 refused at once in the core while programs are told IPv4 only (owner via main 2026-12-03: «a row without IPv6 refuses it fast»). Our DNS then gives no AAAA, but a program can still dial an
/// IPv6 address from a browser's HTTPS-record hint or its cache; through a row that has no IPv6 (all NaiveProxy exits today, every row without `v6` in `zapret-row-caps`) that waited on a dead path and
/// retried: the field archive of 2026-12-02 has 135 failed tunnels to one Cloudflare IPv6 in three minutes, the user's «everything hangs». Refused, the program falls back to IPv4 immediately.
/// Two rules (2026-12-24). The one of the TUN stands before `sniff`: the core judges the first packet of a connection by the rules that come before it, and a sniff rule makes it ACCEPT the connection to read the
/// site name from it. Refused only after that, a browser saw an accepted connection die, showed ERR_CONNECTION_RESET and did not try IPv4 (the owner's PC with native IPv6, a row without it). DNS stays out of it: it is hijacked.
/// The same holds for every way in that people use, not only the TUN (`Fronts`, 2026-12-25): the core answers a SOCKS5 request with «success» as soon as sniff reads from it (an HTTP CONNECT gets its 200 before any rule, that cannot be helped here). The owner's phone went through this PC, and
/// Tailscale in it dialled one IPv6 address 29 times in a minute, each time «connected» and cut, and never tried IPv4.
/// `no_drop` (2026-12-28): without it the core turns the refusal into silence after 50 of them in 30 s, and the program waits again.
/// The other one, for everything else, is placed after the leading service rules (sniff, DNS hijack, the helpers' own process rules: a helper's connection to its server may be IPv6; rules of the app's internal inbounds); private and link-local IPv6 stay allowed.
public static class Ipv6Refusal
{
    public static readonly JsonObject Rule = new() { ["type"] = "logical", ["mode"] = "and", ["rules"] = new JsonArray(new JsonObject { ["ip_version"] = 6 }, new JsonObject { ["ip_is_private"] = true, ["invert"] = true }), ["action"] = "reject", ["no_drop"] = true };

    public static JsonObject Apply(JsonObject plan, bool appsIpv4Only)
    {
        if (!appsIpv4Only || plan["singbox_config"] is not JsonObject config) return plan;
        Insert(config); return plan;
    }

    /// The mode of an ordinary start.
    public const string PlainMode = "Rule";

    /// A start with both families must be able to move to a server without IPv6 while it runs (owner 2026-12-31: a live connection is never cut by us; until 1.1.2 that was a new start of the core). The same refusals and «no AAAA» stand in the config from the
    /// beginning and act only in the mode `ipv4Mode`: a mode is changed by one request, closes no connection and clears the DNS cache. False = the template uses modes for its own ends or holds the DNS in the core's old mode (a condition on the query would stop such a core at
    /// the start), then nothing is added and such a move stays a reconnect. Called after `DnsRuleStrategy.Apply`. Same as Android `AppsIpv4Mode`.
    /// `ipv4Mode`: another name for every start, because the core writes its mode to the cache file and would begin the next session in it.
    public static bool Prepare(JsonObject config, string ipv4Mode)
    {
        if (UsesModes(config["route"]) || UsesModes(config["dns"]) || (config["experimental"]?["clash_api"] as JsonObject)?.ContainsKey("default_mode") == true || config["dns"] is not JsonObject dns || !DnsRuleStrategy.NewMode(config)) return false;
        Insert(config, ipv4Mode); SingboxContracts.EnsureArray(dns, "rules").Insert(0, new JsonObject { ["clash_mode"] = ipv4Mode, ["query_type"] = new JsonArray("AAAA"), ["action"] = "predefined", ["rcode"] = "NOERROR" }); return true;
    }
    static bool UsesModes(JsonNode? node) => node switch { JsonObject o => o.ContainsKey("clash_mode") || o.Any(p => UsesModes(p.Value)), JsonArray a => a.Any(UsesModes), _ => false };
    static JsonObject In(JsonObject rule, string? mode) { if (mode is not null) ((JsonArray)rule["rules"]!).Insert(0, new JsonObject { ["clash_mode"] = mode }); return rule; }

    /// Puts the rule after the leading service rules of `config` (idempotent); `mode`: only while the core is in it.
    public static void Insert(JsonObject config, string? mode = null)
    {
        var rules = SingboxContracts.EnsureArray(SingboxContracts.EnsureObject(config, "route"), "rules");
        if (rules.Any(r => JsonNode.DeepEquals(r, Rule))) return;
        int at = 0;
        while (at < rules.Count && rules[at] is JsonObject r && (r["action"]?.ToString() is "sniff" or "hijack-dns" || r["process_path"] is not null || r["process_name"] is not null || r["inbound"] is not null)) at++;   // the app's own relays (an internal inbound) are never refused
        int sniff = rules.Take(at).ToList().FindIndex(r => r!["action"]?.ToString() == "sniff"); var own = sniff < 0 ? new() : rules.Skip(sniff).Take(at - sniff).OfType<JsonObject>().Where(r => r["process_path"] is not null || r["process_name"] is not null).ToList();
        rules.Insert(at, In((JsonObject)Rule.DeepClone(), mode));
        var fronts = (config["inbounds"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(i => i["tag"]?.ToString() is { Length: > 0 } tag && (i["type"]?.ToString() == "tun" || Fronts.Contains(tag))).Select(i => i["tag"]!.ToString()).ToList();
        if (sniff >= 0 && fronts.Count > 0) rules.Insert(sniff, In(FirstPacketRule(fronts, own), mode));
    }

    /// The ports people, phones and other devices come in through, besides the TUN; the inbounds of the app itself are not among them.
    static readonly HashSet<string> Fronts = new() { "socks-in", "http-in", SingboxContracts.PhonesInboundTag, SingboxContracts.DevicesInboundTag };

    /// The refusal the core can answer with to the very first packet. `own`: the process rules that stand between it and `Rule` (a helper's connection to its server may be IPv6), taken out by name.
    static JsonObject FirstPacketRule(IReadOnlyList<string> fronts, IReadOnlyList<JsonObject> own)
    {
        var all = new JsonArray(new JsonObject { ["inbound"] = new JsonArray(fronts.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()) }, new JsonObject { ["ip_version"] = 6 }, new JsonObject { ["ip_is_private"] = true, ["invert"] = true }, new JsonObject { ["port"] = 53, ["invert"] = true });
        foreach (var rule in own) { var not = new JsonObject { ["invert"] = true }; foreach (var key in new[] { "process_path", "process_name" }) if (rule[key] is { } v) not[key] = v.DeepClone(); all.Add((JsonNode?)not); }
        return new() { ["type"] = "logical", ["mode"] = "and", ["rules"] = all, ["action"] = "reject", ["no_drop"] = true };
    }

    /// Whether `rule` is one of the two refusals.
    public static bool Is(JsonNode? rule) => JsonNode.DeepEquals(rule, Rule) || rule is JsonObject { } o && o["action"]?.ToString() == "reject" && o["rules"] is JsonArray all && all.Any(r => r?["ip_version"]?.ToString() == "6") && all.Any(r => r?["port"]?.ToString() == "53");
}

/// The app's own subscription fetches go THROUGH THE VPN first (owner 2026-12-03: «make the subscription loading go through the proxy VPN first and then directly», «it's better this way, safer»: the provider never sees
/// the request). The fetch reaches the core on a local proxy inbound, where the template's own rules would send a Russian host straight out (`geoip-ru` -> direct), so the subscription hosts on those inbounds are pinned to the
/// VPN outbound before any other rule. Traffic that arrives through TUN keeps the person's rules, so the direct fallback of the fetch stays direct.
public static class OwnFetchRoute
{
    public static JsonObject Apply(JsonObject plan, IReadOnlyCollection<string> hosts)
    {
        if (hosts.Count == 0 || plan["singbox_config"] is not JsonObject config) return plan;
        Insert(config, hosts); return plan;
    }

    public static void Insert(JsonObject config, IReadOnlyCollection<string> hosts)
    {
        var tags = (config["inbounds"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(i => i["type"]?.ToString() is "socks" or "http" or "mixed" && i["tag"]?.ToString() is { Length: > 0 }).Select(i => i["tag"]!.ToString()).ToList();
        var names = hosts.Select(h => h.Trim().ToLowerInvariant()).Where(h => h.Length > 0).Distinct().OrderBy(h => h, StringComparer.Ordinal).ToList();
        if (tags.Count == 0 || names.Count == 0 || config["outbounds"] is not JsonArray outbounds || !outbounds.OfType<JsonObject>().Any(o => o["tag"]?.ToString() == "proxy")) return;
        var domains = names.Where(h => System.Net.IPAddress.TryParse(h.Trim('[', ']'), out _) is false).ToList(); var ips = names.Except(domains).Select(h => h.Trim('[', ']')).Select(a => a.Contains(':') ? a + "/128" : a + "/32").ToList();
        var rule = new JsonObject { ["inbound"] = new JsonArray(tags.Select(t => (JsonNode?)t).ToArray()) };
        if (domains.Count > 0) rule["domain"] = new JsonArray(domains.Select(d => (JsonNode?)d).ToArray()); if (ips.Count > 0) rule["ip_cidr"] = new JsonArray(ips.Select(d => (JsonNode?)d).ToArray());
        rule["action"] = "route"; rule["outbound"] = "proxy";
        var rules = SingboxContracts.EnsureArray(SingboxContracts.EnsureObject(config, "route"), "rules");
        if (rules.Any(r => JsonNode.DeepEquals(r, rule))) return;
        int at = 0; while (at < rules.Count && rules[at] is JsonObject r && r["action"]?.ToString() is "sniff" or "hijack-dns") at++;
        rules.Insert(at, rule);
    }
}

/// A routing rule that sends traffic nowhere stops the whole core: sing-box refuses to start with «parse rule[N]: missing outbound field» (field report 2026-12-03, connect failed every time).
/// Such a rule can come from any source (an editor, a hand edit, an AI-made config). The RUNTIME copy leaves it out and the person is told which rule; their template is not changed.
public static class RouteGuard
{
    /// Top-level route rules whose action is `route` (written or by default) with no outbound, or an outbound that does not exist, are removed. Returns a line per removed rule
    /// (its number in the person's list and what it matched), for the journal and the notice.
    public static List<string> DropRulesWithoutOutbound(JsonObject runtimeConfig)
    {
        var dropped = new List<string>();
        if (runtimeConfig["route"] is not JsonObject route || route["rules"] is not JsonArray rules) return dropped;
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in new[] { "outbounds", "endpoints" }) if (runtimeConfig[section] is JsonArray list) foreach (var o in list.OfType<JsonObject>()) if (o["tag"]?.ToString() is { Length: > 0 } t) tags.Add(t);
        for (int i = rules.Count - 1; i >= 0; i--)
        {
            if (rules[i] is not JsonObject r) continue;
            var action = r["action"]?.ToString() ?? "route"; if (action != "route") continue;
            var outbound = r["outbound"] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
            if (outbound.Length > 0 && tags.Contains(outbound)) continue;
            var matched = string.Join(", ", r.Where(kv => kv.Key is not ("action" or "outbound")).Select(kv => kv.Key)).Trim();
            dropped.Insert(0, $"правило №{i + 1} ({(matched.Length > 0 ? matched : "без условий")}): {(outbound.Length == 0 ? "не указан выход" : $"нет выхода «{outbound}»")}");
            rules.RemoveAt(i);
        }
        return dropped;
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
