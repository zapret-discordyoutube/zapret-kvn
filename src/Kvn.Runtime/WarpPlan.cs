using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// The plan-level half of the WARP entry hop (port of `apply_warp_entry`, `_udp_relays` and `_install_udp_relays` of `engines/singbox/runtime_planner.py`). The module `WarpEntry` edits the sing-box config; this pass knows the helpers:
/// native outbounds (also the pool's, which live in the provider file) get a `detour`; the Xray protect-inbound rule leads into the hop. The Hysteria and Naive helpers dial their server with their own sockets: under the TUN those are captured
/// and their `process_path` rules point to the hop; in the proxy mode nothing captures them, so the main Hysteria helper and the WireGuard/AmneziaWG helper (which binds its socket to the physical interface in every mode) talk to loopback UDP
/// relays of sing-box instead. Safe to run again: the hop is rebuilt from scratch each time.
public static class WarpPlan
{
    public const string UdpRelayPrefix = "__app_warp_udp_";
    /// An AWG packet adds 60 bytes (IPv4) to the inner MTU and must fit the hop (MTU 1330), so the tunnel through the hop is IPv4 only (an IPv6 tunnel address needs an inner MTU of 1280).
    public const int AmneziaInnerMtu = WarpEntry.Mtu - 80;
    public const string Unsupported = "Вход через WARP: не удалось определить адрес сервера WireGuard/AmneziaWG. Выключите вход через WARP или выберите другой сервер.";
    public const string NeedsTun = "В режиме «Прокси» отдельные серверы для сервисов подключаются к серверу мимо sing-box и открыли бы его адрес провайдеру: вход через WARP для них работает в режиме VPN (TUN). Включите режим VPN, выключите вход через WARP или выберите другой сервер.";
    public const string HysteriaUnsupported = "Вход через WARP: не удалось определить адрес сервера Hysteria2. Выключите вход через WARP или выберите другой сервер.";

    /// A loopback UDP port of sing-box that carries one helper's datagrams to its server through the hop.
    public sealed record UdpRelay(string Tag, int Port, string Host, int ServerPort);

    static List<UdpRelay> UdpRelays(JsonObject plan, bool tun, IPlanEnvironment env)
    {
        if (plan["warp_udp_relays"] is JsonArray existing && existing.Count > 0) return existing.Cast<JsonObject>().Select(r => new UdpRelay(r["tag"]!.GetValue<string>(), r["port"]!.GetValue<int>(), r["host"]!.GetValue<string>(), r["server_port"]!.GetValue<int>())).ToList();
        var relays = new List<UdpRelay>();
        if (plan["hysteria_sidecar"] is JsonObject hysteria && !tun)
        {
            var endpoint = HysteriaConfig.ServerEndpoint((JsonObject)hysteria["config"]!) ?? throw new ArgumentException(HysteriaUnsupported);
            int port = env.FreeUdpPort(); relays.Add(new UdpRelay(UdpRelayPrefix + "hysteria", port, endpoint.Host, endpoint.Port)); hysteria["config"] = HysteriaConfig.RelayServerConfig((JsonObject)hysteria["config"]!, RuntimePlanner.ProxyHost, port);
        }
        if (plan["amnezia_sidecar"] is JsonObject amnezia)
        {
            var config = (JsonObject)amnezia["config"]!; var endpointConfig = config["endpoint"] as JsonObject;
            var peers = (endpointConfig?["peers"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
            if (peers.Count == 0 || peers.Any(p => !Kvn.Import.LinkParser.Truthy(p["address"]) || !Kvn.Import.LinkParser.Truthy(p["port"]))) throw new ArgumentException(Unsupported);
            for (int index = 0; index < peers.Count; index++)
            {
                int port = env.FreeUdpPort(); var peer = peers[index];
                relays.Add(new UdpRelay($"{UdpRelayPrefix}amnezia_{index}", port, peer["address"]!.ToString(), int.Parse(peer["port"]!.ToString())));
                peer["address"] = RuntimePlanner.ProxyHost; peer["port"] = port; peer.Remove("race_address");
            }
            // The helper's socket stays on the default route (loopback), not bound to the physical interface; the tunnel is IPv4 only and its inner MTU fits the hop.
            config["unbound"] = true;
            int mtu = endpointConfig!["mtu"] is { } m && Kvn.Import.LinkParser.Truthy(m) ? int.Parse(m.ToString()) : AmneziaInnerMtu; endpointConfig["mtu"] = Math.Min(mtu, AmneziaInnerMtu);
            if (endpointConfig["address"] is JsonArray all) { var v4 = all.Where(a => !(a?.ToString() ?? "").Contains(':')).Select(a => a?.DeepClone()).ToArray(); if (v4.Length > 0) endpointConfig["address"] = new JsonArray(v4); }
        }
        plan["warp_udp_relays"] = new JsonArray(relays.Select(r => (JsonNode?)new JsonObject { ["tag"] = r.Tag, ["port"] = r.Port, ["host"] = r.Host, ["server_port"] = r.ServerPort }).ToArray());
        return relays;
    }

    /// The relays' inbounds and their `direct` rules ahead of the user's routing (the hop re-points the rules).
    static void InstallUdpRelays(JsonObject payload, List<UdpRelay> relays)
    {
        var inbounds = SingboxContracts.EnsureArray(payload, "inbounds");
        for (int i = inbounds.Count - 1; i >= 0; i--) if (inbounds[i] is JsonObject o && (o["tag"]?.ToString() ?? "").StartsWith(UdpRelayPrefix, StringComparison.Ordinal)) inbounds.RemoveAt(i);
        var rules = SingboxContracts.EnsureArray(SingboxContracts.EnsureObject(payload, "route"), "rules");
        for (int i = rules.Count - 1; i >= 0; i--) if (rules[i] is JsonObject r && r["inbound"] is JsonArray tags && tags.Any(t => (t?.ToString() ?? "").StartsWith(UdpRelayPrefix, StringComparison.Ordinal))) rules.RemoveAt(i);
        foreach (var relay in relays)
        {
            inbounds.Add(new JsonObject { ["type"] = "direct", ["tag"] = relay.Tag, ["listen"] = RuntimePlanner.ProxyHost, ["listen_port"] = relay.Port, ["network"] = "udp", ["override_address"] = relay.Host, ["override_port"] = relay.ServerPort });
            rules.Insert(0, new JsonObject { ["inbound"] = new JsonArray((JsonNode?)relay.Tag), ["outbound"] = "direct" });
        }
    }

    /// WARP as the entry hop to our server (owner decision 2026-11-25). `plan` is the planner's output; it is edited in place.
    /// `slotHelperPaths`: the executables of the service-slot helpers (each dials its own server with its own sockets, like the Hysteria helper; the slots refuse to start helpers in the proxy mode with the hop on).
    public static void Apply(JsonObject plan, string profilePath, bool tun, IPlanEnvironment env, IEnumerable<string>? slotHelperPaths = null)
    {
        var paths = new List<string>(); if (plan["hysteria_sidecar"] is JsonObject && tun) paths.Add(env.Path("HYSTERIA_PATH_DEFAULT"));
        if (slotHelperPaths is not null) paths.AddRange(slotHelperPaths);
        // naive dials its server with its own TCP sockets: under the TUN its `process_path` rule leads into the hop; in the proxy mode nothing captures it and it cannot be relayed.
        if (plan["naive_sidecar"] is JsonObject) paths.Add(env.Path("NAIVE_PATH_DEFAULT"));
        if (paths.Count > 0 && !tun) throw new ArgumentException(NeedsTun);
        var clock = System.Diagnostics.Stopwatch.StartNew(); var config = (JsonObject)plan["singbox_config"]!;
        var inbounds = new List<string>(); if (plan["xray_sidecar"] is JsonObject) inbounds.Add(RuntimePlanner.ProtectInboundTag);
        // The helpers that dial with their own UDP socket talk to a loopback relay of sing-box.
        var relays = UdpRelays(plan, tun, env); InstallUdpRelays(config, relays); inbounds.AddRange(relays.Select(r => r.Tag));
        var pool = plan["provider_payload"] is JsonObject provider ? provider["outbounds"] as JsonArray : null;
        // The account registration and the server names must resolve OUTSIDE the tunnel: the default DNS goes through the proxy, which waits for the hop, which waits for the registration.
        var tags = ((config["dns"] as JsonObject)?["servers"] as JsonArray)?.OfType<JsonObject>().Select(s => s["tag"]?.ToString() ?? "None").ToHashSet() ?? new HashSet<string>();
        var helperNames = new List<string>();
        if (plan["xray_sidecar"] is JsonObject xray && (xray["config"] as JsonObject)?["outbounds"] is JsonArray xo) foreach (var o in xo.OfType<JsonObject>()) helperNames.AddRange(Desync.ServerHosts(o));
        helperNames.AddRange(relays.Select(r => r.Host));
        var result = WarpEntry.Apply(config, profilePath, tags.Contains("bootstrap-dns") ? "bootstrap-dns" : null, paths, inbounds, pool, helperNames);
        var misuse = WarpEntry.Violations(config, paths, inbounds, pool);
        if (misuse.Count > 0) throw new ArgumentException($"WARP может быть только входом к серверу, найдено другое использование: {misuse[0]}.");
        plan["warp_entry"] = new JsonObject { ["chained"] = result.Chained, ["rerouted"] = result.Rerouted }; plan["warp_entry_millis"] = (int)clock.ElapsedMilliseconds;
    }
}
