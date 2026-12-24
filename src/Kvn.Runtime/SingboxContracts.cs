using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
namespace Kvn.Runtime;

public sealed record SingboxDocument(string SourceName, string Text, string TextHash, JsonObject Payload);

/// Port of the template "contract" layer of `engines/singbox/runtime_planner.py`: the app-owned fixes every plan starts with
/// (inbounds, local proxy ports, metrics port, TUN adapter name, speed-test direct route). Works on a COPY of the user's JSON.
public static class SingboxContracts
{
    public const string PublicProxyListen = "0.0.0.0", LoopbackProxyListen = "127.0.0.1";
    public const int DefaultSocksPort = 1390, DefaultHttpPort = 1391, ClashApiPort = 19090;
    public const string InternalSocksTag = "app-internal-socks-in", InternalHttpTag = "app-internal-http-in";
    public const string PhonesInboundTag = "lan-phones-in", DevicesInboundTag = "lan-devices-in";
    static readonly HashSet<string> ProxyInboundTypes = new() { "socks", "http", "mixed" };

    /// `text` is what Python's text-mode file read yields: universal newlines (CRLF and CR become LF) before hashing and parsing.
    public static SingboxDocument Parse(string sourceName, string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        JsonNode? node; try { node = JsonNode.Parse(text); } catch (System.Text.Json.JsonException e) { throw new ArgumentException($"{sourceName}: Ошибка синтаксиса JSON: {e.Message}"); }
        if (node is not JsonObject obj) throw new ArgumentException($"{sourceName}: корень JSON должен быть объектом");
        return new SingboxDocument(sourceName, text, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant(), obj);
    }

    // ---- helpers (`_ensure_dict`, `_ensure_list`) ----
    public static JsonObject EnsureObject(JsonObject parent, string key) { if (parent[key] is JsonObject o) return o; var c = new JsonObject(); parent[key] = c; return c; }
    public static JsonArray EnsureArray(JsonObject parent, string key) { if (parent[key] is JsonArray a) return a; var c = new JsonArray(); parent[key] = c; return c; }
    static string Lower(JsonNode? n) => (n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString() ?? "").Trim().ToLowerInvariant();

    /// `strip_singbox_proxy_inbounds`: drops socks/http/mixed inbounds (the app installs its own).
    public static int StripProxyInbounds(JsonObject payload)
    {
        if (payload["inbounds"] is not JsonArray inbounds) return 0;
        var keep = new JsonArray(); int removed = 0;
        foreach (var item in inbounds)
        {
            if (item is not JsonObject o) { keep.Add(item?.DeepClone()); continue; }
            var type = Lower(o["type"] is { } t && Lower(t).Length > 0 ? o["type"] : o["protocol"]);
            if (!ProxyInboundTypes.Contains(type)) keep.Add(o.DeepClone()); else removed++;
        }
        if (removed > 0) payload["inbounds"] = keep; return removed;
    }

    public static int StripTunInbounds(JsonObject payload)
    {
        if (payload["inbounds"] is not JsonArray inbounds) return 0;
        var keep = new JsonArray(); int removed = 0;
        foreach (var item in inbounds) { if (item is JsonObject o && Lower(o["type"]) == "tun") removed++; else keep.Add(item?.DeepClone()); }
        if (removed > 0) payload["inbounds"] = keep; return removed;
    }

    public static ProxyPortSelection EnsureProxyRuntimeContract(JsonObject payload, IPlanEnvironment env, ISet<int>? allowedProxyPorts = null, string listen = PublicProxyListen)
    {
        var inbounds = EnsureArray(payload, "inbounds"); var excluded = new HashSet<int>();
        foreach (var item in inbounds) if (item is JsonObject o && o["listen_port"] is { } lp && int.TryParse(lp.ToString(), out var port) && port > 0) excluded.Add(port);
        var allowed = new HashSet<int>((allowedProxyPorts ?? new HashSet<int>()).Where(p => p > 0));
        bool Available(int port) => !excluded.Contains(port) && (allowed.Contains(port) || env.IsLocalPortFree(listen, port));
        ProxyPortSelection? selection = null;
        for (int attempt = 0; attempt < 500; attempt++)
        {
            var wanted = env.RequestedProxyPorts; int socks = wanted.Socks + attempt * 2, http = wanted.Http + attempt * 2; if (http > 65535 || socks > 65535) break;
            if (socks != http && Available(socks) && Available(http)) { selection = new(wanted.Socks, wanted.Http, socks, http); break; }
        }
        if (selection is null) throw new InvalidOperationException("Не удалось подобрать свободные локальные SOCKS/HTTP порты для sing-box.");
        var socksIn = new JsonObject { ["type"] = "mixed", ["tag"] = "socks-in", ["listen"] = listen, ["listen_port"] = selection.SocksPort };
        var httpIn = new JsonObject { ["type"] = "http", ["tag"] = "http-in", ["listen"] = listen, ["listen_port"] = selection.HttpPort };
        inbounds.Add(socksIn); inbounds.Add(httpIn);
        if (env.PhoneLogins.Count > 0) selection = selection with { PhonesPort = AddLanInbound(inbounds, env, "socks", PhonesInboundTag, env.PhoneLogins, env.RequestedPhonesPort, new(excluded) { selection.SocksPort, selection.HttpPort }, "телефонов") };
        if (env.DeviceLogin is { } device) selection = selection with { DevicesPort = AddLanInbound(inbounds, env, "mixed", DevicesInboundTag, new[] { device }, env.RequestedDevicesPort, new(excluded) { selection.SocksPort, selection.HttpPort, selection.PhonesPort }, "устройств") };
        if (env.LocalProxyAuth is not { } auth) return selection;
        // A password on the ports of the Settings: the two inbounds ask for it. The app's own checks (probes, smart switch, reports, updates) must not need it, so they get two loopback inbounds of their own on ephemeral ports.
        foreach (var inbound in new[] { socksIn, httpIn }) inbound["users"] = new JsonArray(new JsonObject { ["username"] = auth.User, ["password"] = auth.Password });
        if (env.LocalProxyBlocksUdp) EnsureArray(EnsureObject(payload, "route"), "rules").Insert(0, new JsonObject { ["inbound"] = new JsonArray((JsonNode?)"socks-in"), ["network"] = "udp", ["action"] = "reject" });
        var taken = new HashSet<int>(excluded) { selection.SocksPort, selection.HttpPort }; if (selection.PhonesPort > 0) taken.Add(selection.PhonesPort); if (selection.DevicesPort > 0) taken.Add(selection.DevicesPort);
        int internalSocks = env.FindFreePort(selection.HttpPort + 100, null, taken, true); taken.Add(internalSocks); int internalHttp = env.FindFreePort(internalSocks + 1, null, taken, true);
        inbounds.Add(new JsonObject { ["type"] = "mixed", ["tag"] = InternalSocksTag, ["listen"] = "127.0.0.1", ["listen_port"] = internalSocks });
        inbounds.Add(new JsonObject { ["type"] = "http", ["tag"] = InternalHttpTag, ["listen"] = "127.0.0.1", ["listen_port"] = internalHttp });
        return selection with { InternalSocksPort = internalSocks, InternalHttpPort = internalHttp };
    }

    /// The SOCKS5 inbound of the phones that use this PC's VPN (owner 2026-12-17, `Kvn.Services.Sharing.PhoneShare`): on all addresses (the firewall rule lets only the local subnet in), one login per phone, UDP allowed
    /// (calls and games of the phone). The port the phones were given is kept while it is free; otherwise the next free one is taken and the phones need a new QR code (the app says so).
    /// The other devices (`lan-devices-in`, one login for all of them) are built the same way, only their inbound speaks HTTP too: an iPhone and a browser know no SOCKS5 password.
    static int AddLanInbound(JsonArray inbounds, IPlanEnvironment env, string type, string tag, IReadOnlyList<(string User, string Password)> logins, int wanted, HashSet<int> taken, string whom)
    {
        int port = 0;
        for (int candidate = wanted; candidate <= 65535 && candidate < wanted + 200; candidate++)
            if (!taken.Contains(candidate) && env.IsLocalPortFree(PublicProxyListen, candidate)) { port = candidate; break; }
        if (port == 0) throw new InvalidOperationException($"Не удалось подобрать свободный порт для {whom}.");
        var users = new JsonArray(); foreach (var (user, password) in logins) users.Add(new JsonObject { ["username"] = user, ["password"] = password });
        inbounds.Add(new JsonObject { ["type"] = type, ["tag"] = tag, ["listen"] = PublicProxyListen, ["listen_port"] = port, ["users"] = users });
        return port;
    }

    /// The ports without a password are for the home network only (owner 2026-12-21). The firewall rule already says so, but it is by program: an «allow» the person once gave the core in Windows' own prompt opens the ports to everyone. So the
    /// core itself refuses a source that is not a private address (this PC's own loopback is private too). Android has the same rule (`openShareGuardRule`).
    /// Called last, on the finished plan: nothing may stand before it in the route.
    public static JsonObject GuardOpenPorts(JsonObject plan)
    {
        EnsureArray(EnsureObject((JsonObject)plan["singbox_config"]!, "route"), "rules").Insert(0, new JsonObject
        {
            ["type"] = "logical", ["mode"] = "and", ["action"] = "reject",
            ["rules"] = new JsonArray(new JsonObject { ["inbound"] = new JsonArray((JsonNode?)"socks-in", (JsonNode?)"http-in") }, new JsonObject { ["source_ip_is_private"] = true, ["invert"] = true }),
        });
        return plan;
    }

    /// Gives clash_api a bindable port (Windows may reserve 19090); no free port -> clash_api is removed, live metrics are secondary.
    public static int EnsureMetricsContract(JsonObject payload, IPlanEnvironment env)
    {
        var experimental = EnsureObject(payload, "experimental");
        int port;
        try { port = env.FindFreePort(ClashApiPort, Enumerable.Range(ClashApiPort, 500), PortsUsedIn(payload)); }   // never a port the same config already gives to a listener or a relay
        catch (InvalidOperationException) { experimental.Remove("clash_api"); if (experimental.Count == 0) payload.Remove("experimental"); return 0; }
        EnsureObject(experimental, "clash_api")["external_controller"] = $"127.0.0.1:{port}"; return port;
    }

    /// Every port number the config already uses (listeners, relays, servers): two roles must never get the same port from two separate «is it free» tests, nothing is held between them.
    static ISet<int> PortsUsedIn(JsonNode? node)
    {
        var used = new HashSet<int>();
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o: foreach (var (key, value) in o) { if (key is "listen_port" or "server_port" or "port" && value is JsonValue v && v.TryGetValue<int>(out var number) && number > 0) used.Add(number); Walk(value); } break;
                case JsonArray a: foreach (var item in a) Walk(item); break;
            }
        }
        Walk(node); return used;
    }

    /// Every TUN launch gets a fresh `xftun` adapter name; the speed-test helper is kept out of the tunnel.
    public static void EnsureTunRuntimeContract(JsonObject payload, IPlanEnvironment env)
    {
        if (payload["inbounds"] is not JsonArray inbounds) return; bool hasTun = false;
        foreach (var item in inbounds) if (item is JsonObject o && Lower(o["type"]) == "tun") { o["interface_name"] = env.NextTunInterfaceName(); hasTun = true; }
        if (hasTun) EnsureSpeedTestProcessDirectRoute(payload, env.SpeedTest);
    }

    public static void EnsureSpeedTestProcessDirectRoute(JsonObject payload, SpeedTestPaths paths)
    {
        if (payload["outbounds"] is not JsonArray outbounds || !outbounds.Any(i => i is JsonObject o && o["tag"]?.ToString() == "direct")) return;
        var rules = EnsureArray(EnsureObject(payload, "route"), "rules");
        var executables = new[] { paths.Xray, paths.Hysteria, paths.SingBox };
        JsonObject NewRule() => new() { ["process_path"] = new JsonArray(executables.Select(x => (JsonNode?)x).ToArray()), ["action"] = "route", ["outbound"] = "direct" };
        for (int i = 0; i < rules.Count; i++)
            if (rules[i] is JsonObject r && r["process_path"] is JsonArray pp && pp.Any(x => executables.Contains(x?.ToString() ?? ""))) { rules[i] = NewRule(); return; }
        int insertAt = 0;
        for (int i = 0; i < rules.Count; i++)
        {
            if (rules[i] is not JsonObject r) continue;
            if (r["action"]?.ToString() == "sniff" || r["protocol"]?.ToString() == "dns") { insertAt = i + 1; continue; }
            break;
        }
        rules.Insert(insertAt, NewRule());
    }

    /// The contract layer for TUN mode: loopback proxy, metrics, fresh TUN name (`plan_singbox_runtime`'s first half).
    public static (JsonObject runtime, ProxyPortSelection selection, int clashApiPort) ApplyForTun(SingboxDocument doc, IPlanEnvironment env, bool shareLan = false)
    {
        var rt = (JsonObject)doc.Payload.DeepClone(); StripProxyInbounds(rt);
        var sel = EnsureProxyRuntimeContract(rt, env, null, shareLan ? PublicProxyListen : LoopbackProxyListen);
        int clash = EnsureMetricsContract(rt, env); EnsureTunRuntimeContract(rt, env); return (rt, sel, clash);
    }

    /// The contract layer for proxy mode (`plan_singbox_proxy_runtime`'s first half). The old app always listened on all addresses here and left the closing to the firewall; now that the ports with a password open the firewall for the core as a
    /// whole (sharing on the page «Устройства»), the ones without it listen on loopback until the person opens them (`shareLan`), as in TUN mode.
    public static (JsonObject runtime, ProxyPortSelection selection, int clashApiPort) ApplyForProxy(SingboxDocument doc, IPlanEnvironment env, bool shareLan = false)
    {
        var rt = (JsonObject)doc.Payload.DeepClone(); StripProxyInbounds(rt); StripTunInbounds(rt); UnbindProxyMode(rt);
        var sel = EnsureProxyRuntimeContract(rt, env, null, shareLan ? PublicProxyListen : LoopbackProxyListen); int clash = EnsureMetricsContract(rt, env); return (rt, sel, clash);
    }

    /// Proxy mode has no TUN of ours, so nothing must steer the core's own sockets around it: `auto_detect_interface` only ties every outgoing socket to the interface sing-box guessed as the default.
    /// On a PC where that tie is wrong, every dial fails in 1 ms with «connectex: The requested address is not valid in its context» (WSAEADDRNOTAVAIL) while the same PC's ordinary sockets work (owner's journal 2026-12-06,
    /// 0.9.3: all server dials of the protect path failed, the app's own direct checks answered; upstream SagerNet/sing-box#4573). So in proxy mode the core dials like any program, by the system's routes. TUN mode keeps it: there it prevents loops.
    public static void UnbindProxyMode(JsonObject runtime) { if (runtime["route"] is JsonObject route && route.ContainsKey("auto_detect_interface")) route["auto_detect_interface"] = false; }
}
