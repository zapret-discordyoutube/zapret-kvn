using System.Text.Json.Nodes;
using Kvn.Domain;
namespace Kvn.Slots;

/// A native-core process behind the slot's relay.
public sealed record SlotHelper(ProtocolCore Core, string NodeId, int RelayPort, string Username, string Password);

/// The slot's stable loopback SOCKS relay: present for every slot, so a later move to a Hysteria2 or VLESS server only starts a helper behind it (no sing-box restart).
public sealed record SlotRelay(string Tag, int Port, string Username, string Password)
{
    public SlotHelper Helper(ProtocolCore core, string nodeId) => new(core, nodeId, Port, Username, Password);
}

/// How one slot reaches its server at launch. `MemberTag` is the selector member to pin through the Clash API (`proxy`, a provider member, the relay or the native out); `Note`: why the slot follows the main server
/// although it has a server (shown in the log).
public sealed record SlotRuntimePlan(string SlotId, string MemberTag, SlotHelper? Helper = null, string Note = "", string? ServerId = null, SlotRelay? Relay = null);

/// What the planner needs to know about a server of a slot: the identity and the way to build it for sing-box.
public sealed record SlotServer(SlotNode Node, Func<string, JsonObject> BuildNativeOutbound);

/// How each ticked slot reaches its server at launch (port of `slots/runtime_plan.py`; docs/SERVICE_SLOTS.md "Phase 3 plan"). Edits the runtime COPY of the sing-box config (app-owned launch artifact, never the user's
/// file) and says which helper process each slot needs. The slot follows the main server (no server of its own, or the same server): member `proxy`. A sing-box-core server: a member of the launch provider when it is
/// there (hot moves between such servers), otherwise its native outbound `zapret-slot-out-<id>`. A server with its own native core (Hysteria2, VLESS): a stable loopback SOCKS relay
/// `zapret-slot-relay-<id>`, and behind it that core's own process (owner 2026-11-16: «one per server»). AWG slots are not supported yet: the slot follows the main server and says why.
public static class SlotRuntime
{
    /// The file-name stem of a slot helper's own executable copy (`<name>-slot-<id>.exe`): the same word in the process, the config file and the direct route rule.
    public static string HelperCoreName(ProtocolCore core) => core switch { ProtocolCore.Hysteria => "hysteria", ProtocolCore.Naive => "naive", _ => "xray" };

    /// The DNS rules of one slot (`zapret-slot-dns-<id>`) of a runtime config.
    static IEnumerable<JsonObject> SlotDnsRules(JsonObject runtimeConfig, string slotId) =>
        (runtimeConfig["dns"] as JsonObject)?["rules"] is JsonArray rules ? rules.OfType<JsonObject>().Where(r => Str(r["server"]) == SlotConfig.DnsTag(slotId)) : Enumerable.Empty<JsonObject>();

    /// NaiveProxy exits refuse IPv6 destinations (the CONNECT is answered 200 and then closed), and a slot cannot restart to IPv4 the way the main connection does (its server moves without a restart): the DNS rules of a slot
    /// whose server is a Naive key never hand out AAAA answers. A rule that already says `ipv4_only` is left as it is. Returns the number of rules changed.
    public static int ForceIpv4Dns(JsonObject runtimeConfig, string slotId)
    {
        int changed = 0;
        foreach (var rule in SlotDnsRules(runtimeConfig, slotId)) if (!string.Equals(Str(rule["strategy"]), "ipv4_only", StringComparison.OrdinalIgnoreCase)) { rule["strategy"] = "ipv4_only"; changed++; }
        return changed;
    }

    /// True when every DNS rule of every given slot already answers IPv4 only: a Naive server may then be moved into those slots without a restart.
    public static bool SlotsAnswerIpv4Only(JsonObject runtimeConfig, IEnumerable<string> slotIds) =>
        slotIds.All(id => { var rules = SlotDnsRules(runtimeConfig, id).ToList(); return rules.Count > 0 && rules.All(r => string.Equals(Str(r["strategy"]), "ipv4_only", StringComparison.OrdinalIgnoreCase)); });

    public const string RelayPrefix = "zapret-slot-relay-", OutPrefix = "zapret-slot-out-", Loopback = "127.0.0.1";
    /// The helper would dial its server outside sing-box and show the address to the provider (WARP entry, proxy mode).
    public const string HelperFollowsMain = "вход через WARP: в режиме «Прокси» сервер этого сервиса идёт мимо sing-box, сервис использует основной сервер";

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static List<string> SlotSelectorIds(JsonObject config)
    {
        var ids = new List<string>();
        if (config["outbounds"] is JsonArray outbounds)
            foreach (var o in outbounds)
            {
                var tag = o is JsonObject jo ? Str(jo["tag"]) : null;
                if (tag is not null && tag.StartsWith(SlotConfig.SelectorPrefix, StringComparison.Ordinal) && !tag.StartsWith(SlotConfig.DnsPrefix, StringComparison.Ordinal) && !tag.StartsWith(RelayPrefix, StringComparison.Ordinal) && !tag.StartsWith(OutPrefix, StringComparison.Ordinal))
                    ids.Add(tag[SlotConfig.SelectorPrefix.Length..]);
            }
        return ids;
    }

    /// Edits `runtimeConfig` in place and returns one plan per slot selector found in it. `providerTags` maps a node id to its provider member (`__app_nodes/node_<hash>`) when the launch provider exists.
    public static List<SlotRuntimePlan> Plan(JsonObject runtimeConfig, IReadOnlyDictionary<string, SlotServer?> assignments, string? mainNodeId, IReadOnlyDictionary<string, string> providerTags, string providerTag,
        Func<int> allocatePort, Func<string, (string User, string Password)> credentials, bool helpersAllowed = true)
    {
        var outbounds = runtimeConfig["outbounds"] as JsonArray ?? new JsonArray(); runtimeConfig["outbounds"] = outbounds;
        var byTag = new Dictionary<string, JsonObject>(); foreach (var o in outbounds) if (o is JsonObject jo && Str(jo["tag"]) is { } t) byTag[t] = jo;
        var plans = new List<SlotRuntimePlan>();
        foreach (var slotId in SlotSelectorIds(runtimeConfig))
        {
            var selector = byTag[SlotConfig.SelectorPrefix + slotId]; assignments.TryGetValue(slotId, out var server);
            var (user, password) = credentials($"slot-{slotId}");
            var relay = new SlotRelay(RelayPrefix + slotId, allocatePort(), user, password);
            ReplaceOrAppend(outbounds, new JsonObject { ["type"] = "socks", ["tag"] = relay.Tag, ["server"] = Loopback, ["server_port"] = relay.Port, ["username"] = relay.Username, ["password"] = relay.Password, ["inet4_bind_address"] = Loopback });
            var plan = PlanOne(slotId, server, mainNodeId, providerTags, relay, outbounds, helpersAllowed) with { Relay = relay };
            var members = new List<string> { SlotConfig.ProxyTag, relay.Tag };
            if (!members.Contains(plan.MemberTag) && !plan.MemberTag.StartsWith(providerTag + "/", StringComparison.Ordinal)) members.Add(plan.MemberTag);
            selector["type"] = "selector"; selector["outbounds"] = new JsonArray(members.Select(m => (JsonNode?)JsonValue.Create(m)).ToArray());
            if (providerTags.Count > 0) selector["providers"] = new JsonArray(JsonValue.Create(providerTag)); else selector.Remove("providers");
            // A provider member is registered after the selector is built, so it cannot be the default: the controller pins it through the Clash API before traffic is exposed, as it does for `proxy`.
            selector["default"] = members.Contains(plan.MemberTag) ? plan.MemberTag : SlotConfig.ProxyTag;
            selector["interrupt_exist_connections"] = true;
            plans.Add(plan);
        }
        return plans;
    }

    static SlotRuntimePlan PlanOne(string slotId, SlotServer? server, string? mainNodeId, IReadOnlyDictionary<string, string> providerTags, SlotRelay relay, JsonArray outbounds, bool helpersAllowed)
    {
        if (server is null || server.Node.Id == mainNodeId) return new SlotRuntimePlan(slotId, SlotConfig.ProxyTag, ServerId: server?.Node.Id);
        var node = server.Node;
        switch (node.Core)
        {
            case ProtocolCore.SingBox:
            {
                if (providerTags.TryGetValue(node.Id, out var member) && member.Length > 0) return new SlotRuntimePlan(slotId, member, ServerId: node.Id);
                var tag = OutPrefix + slotId; JsonObject native;
                try { native = server.BuildNativeOutbound(tag); }
                catch (ArgumentException e) { return new SlotRuntimePlan(slotId, SlotConfig.ProxyTag, Note: $"сервер не собрать для sing-box: {e.Message}", ServerId: node.Id); }
                ReplaceOrAppend(outbounds, native);
                return new SlotRuntimePlan(slotId, tag, ServerId: node.Id);
            }
            case ProtocolCore.Hysteria or ProtocolCore.Xray or ProtocolCore.Naive:
                if (!helpersAllowed) return new SlotRuntimePlan(slotId, SlotConfig.ProxyTag, Note: HelperFollowsMain, ServerId: node.Id);
                return new SlotRuntimePlan(slotId, relay.Tag, relay.Helper(node.Core, node.Id), ServerId: node.Id);
            default: return new SlotRuntimePlan(slotId, SlotConfig.ProxyTag, Note: "серверы AWG для отдельных сервисов пока не поддерживаются", ServerId: node.Id);
        }
    }

    static void ReplaceOrAppend(JsonArray outbounds, JsonObject payload)
    {
        var tag = Str(payload["tag"]);
        for (int i = 0; i < outbounds.Count; i++) if (outbounds[i] is JsonObject o && Str(o["tag"]) == tag) { outbounds[i] = payload; return; }
        outbounds.Add(payload);
    }

    /// The config of a slot's own Xray: the slot relay in, that one server out. Its connection to the server leaves the TUN by the process rule of the Xray executable (app-owned safety contract, like the Hysteria
    /// sidecar's `process_path -> direct`).
    public static JsonObject XrayHelperConfig(SlotHelper helper, JsonObject outbound)
    {
        var server = (JsonObject)outbound.DeepClone(); server["tag"] = "proxy";
        return new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning" },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["tag"] = "slot-relay-in", ["protocol"] = "socks", ["listen"] = Loopback, ["port"] = helper.RelayPort,
                ["settings"] = new JsonObject { ["auth"] = "password", ["accounts"] = new JsonArray(new JsonObject { ["user"] = helper.Username, ["pass"] = helper.Password }), ["udp"] = true },
                ["sniffing"] = new JsonObject { ["enabled"] = true, ["destOverride"] = new JsonArray("http", "tls", "quic"), ["routeOnly"] = true },
            }),
            ["outbounds"] = new JsonArray(server, new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom", ["settings"] = new JsonObject() }),
            ["routing"] = new JsonObject { ["domainStrategy"] = "AsIs", ["rules"] = new JsonArray(new JsonObject { ["type"] = "field", ["inboundTag"] = new JsonArray("slot-relay-in"), ["outboundTag"] = "proxy" }) },
        };
    }

    /// The cores that can run as a helper behind a slot relay.
    public static readonly ProtocolCore[] HelperCores = { ProtocolCore.Hysteria, ProtocolCore.Xray, ProtocolCore.Naive };

    /// The direct route for the executable copies of EVERY helper a slot could run, not only the helpers present at launch: a slot that starts on the main server (or on a sing-box server) can be moved to a Hysteria2, Xray or Naive
    /// server while the connection runs, and that helper's own connection to its server must not re-enter the TUN either. A copy that is never started costs nothing: the rule names a path that no process has.
    public static void EnsureSlotHelperCopiesDirect(JsonObject runtimeConfig, IEnumerable<SlotRuntimePlan> plans, Func<ProtocolCore, string, string> executable) =>
        EnsureHelperDirectRoutes(runtimeConfig, plans.SelectMany(p => HelperCores.Select(core => p with { Helper = new SlotHelper(core, p.ServerId ?? "", 0, "", "") })), executable);

    /// A slot helper's own connection to its server must not re-enter the TUN (the same app-owned safety contract as the main Hysteria sidecar's `process_path -> direct`): one rule ahead of the user's routing, for the
    /// executables of the helpers this launch runs (each slot helper runs from its own copy, `executable(core, slotId)`).
    public static void EnsureHelperDirectRoutes(JsonObject runtimeConfig, IEnumerable<SlotRuntimePlan> plans, Func<ProtocolCore, string, string> executable)
    {
        var executables = plans.Where(p => p.Helper is not null).Select(p => executable(p.Helper!.Core, p.SlotId)).Distinct().Order(StringComparer.Ordinal).ToList();
        if (executables.Count == 0) return;
        var route = runtimeConfig["route"] as JsonObject ?? new JsonObject(); runtimeConfig["route"] = route; var rules = route["rules"] as JsonArray ?? new JsonArray(); route["rules"] = rules;
        foreach (var rule in rules)
            if (rule is JsonObject r && Str(r["outbound"]) == "direct" && r["process_path"] is JsonArray known)
            { var have = known.Select(k => k?.ToString() ?? "").ToHashSet(); executables = executables.Where(e => !have.Contains(e)).ToList(); }
        if (executables.Count > 0) rules.Insert(0, new JsonObject { ["process_path"] = new JsonArray(executables.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray()), ["action"] = "route", ["outbound"] = "direct" });
    }
}
