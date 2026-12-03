using System.Text.Json.Nodes;
using Kvn.Domain;
using Kvn.Runtime;
namespace Kvn.Slots;

/// A server picked for a slot, with what the planner needs to build it for sing-box.
public sealed record SlotAssigned(SlotNode Node, PlanNode Plan);

/// The planner pass of the service slots (port of `attach_service_slots` in `engines/singbox/runtime_planner.py`): the slot selectors the user's JSON already has get their launch contract on the runtime copy: the
/// servers, the helpers' relays, the helpers' direct route and the server-name bootstrap of a slot's own sing-box outbound. Nothing when no slot is ticked.
public static class SlotPlanner
{
    public const int RelayPortStart = 11820, RelayPortCount = 40;
    public const string ProviderTag = "__app_nodes";

    /// Edits `plan` in place (its runtime config) and returns one plan per slot selector; `plan["slot_plans"]` carries them as JSON for the log.
    public static List<SlotRuntimePlan> Attach(JsonObject plan, IReadOnlyDictionary<string, SlotAssigned?> assignments, string? mainNodeId, bool ipv6First, bool helpersAllowed, IPlanEnvironment env, Func<ProtocolCore, string, string> helperExecutable, string? strictFamily = null)
    {
        var config = (JsonObject)plan["singbox_config"]!; var plans = new List<SlotRuntimePlan>();
        if (SlotRuntime.SlotSelectorIds(config).Count == 0) { plan["slot_plans"] = new JsonArray(); return plans; }
        var providerTags = new Dictionary<string, string>();
        if (plan["provider_payload"] is not null && plan["selector_tags"] is JsonObject tags) foreach (var kv in tags) providerTags[kv.Key] = kv.Value!.ToString();
        var taken = new HashSet<int>();
        int Allocate() { var port = env.FindFreePort(RelayPortStart, Enumerable.Range(RelayPortStart, RelayPortCount), taken, allowEphemeralFallback: true); taken.Add(port); return port; }
        var servers = assignments.ToDictionary(kv => kv.Key, kv => kv.Value is null ? null : new SlotServer(kv.Value.Node, tag =>
        {
            var outbound = SingboxOutbound.Build(kv.Value.Plan, tag);
            RuntimePlanner.EnsureProxyServerBootstrapContract(config, outbound, kv.Value.Plan.Server, ipv6First, env, strictFamily);
            return outbound;
        }));
        plans = SlotRuntime.Plan(config, servers, mainNodeId, providerTags, ProviderTag, Allocate, prefix => env.LoopbackCredentials(prefix, 24), helpersAllowed);
        foreach (var p in plans) if (p.Helper?.Core == ProtocolCore.Naive) SlotRuntime.ForceIpv4Dns(config, p.SlotId);
        SlotRuntime.EnsureSlotHelperCopiesDirect(config, plans, helperExecutable);
        plan["slot_plans"] = new JsonArray(plans.Select(p => (JsonNode?)new JsonObject { ["slot"] = p.SlotId, ["member"] = p.MemberTag, ["server"] = p.ServerId, ["helper"] = p.Helper?.Core.ToString(), ["note"] = p.Note }).ToArray());
        return plans;
    }
}
