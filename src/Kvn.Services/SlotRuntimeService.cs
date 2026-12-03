using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Import;
using Kvn.Runtime;
using Kvn.Slots;
namespace Kvn.Services;

/// Runs the service-slot helpers next to sing-box of ONE connection (port of `application/slot_runtime_service.py`; docs/SERVICE_SLOTS.md "Phase 3 plan"). Isolation is the rule: a slot never fails the main
/// connection. The helpers start after sing-box is up, each from its own executable copy with its own config; a helper that does not start leaves its slot on the main server (`proxy`) and says so in the log. The helpers
/// end with the session. A slot moves to another server without touching the main path: a server with its own native core gets a helper behind the slot's stable relay, a sing-box-core server of the provider is one Clash API `select`.
public sealed class SlotRuntimeService
{
    /// Connect-log note: a slot's own Xray gets mux, XHTTP connection rotation and fragmentation, not packet tricks.
    public const string DesyncNote = "пакеты-обманки маскировки у сервера слота не применяются";

    readonly ConnectionSession _session; readonly int _clashApiPort; readonly IReadOnlyDictionary<string, string> _providerTags; readonly Func<bool> _helpersAllowed; readonly Func<PlanNode, PlanNode> _mask; readonly bool _slotsAnswerIpv4Only;
    readonly Dictionary<string, SlotRuntimePlan> _plans = new(); readonly Dictionary<string, ManagedProcess> _helpers = new(); readonly SemaphoreSlim _gate = new(1, 1);

    public SlotRuntimeService(ConnectionSession session, IReadOnlyList<SlotRuntimePlan> plans, int clashApiPort, IReadOnlyDictionary<string, string> providerTags, string? mainNodeId, Func<bool>? helpersAllowed = null, Func<PlanNode, PlanNode>? mask = null, bool slotsAnswerIpv4Only = false)
    {
        _slotsAnswerIpv4Only = slotsAnswerIpv4Only;
        _session = session; _clashApiPort = clashApiPort; _providerTags = providerTags; MainNodeId = mainNodeId; _helpersAllowed = helpersAllowed ?? (() => true); _mask = mask ?? (n => n);
        foreach (var plan in plans) _plans[plan.SlotId] = plan;
    }

    public string? MainNodeId { get; }
    public event Action<string>? Log;
    /// A helper did not start (or died): the slot and the server it failed for.
    public event Action<string, string>? HelperFailed;
    /// A slot was started, moved or stopped.
    public event Action? Changed;

    public IReadOnlyList<string> ActiveSlots => _plans.Keys.ToList();
    public string? ServerOf(string slotId) => _plans.TryGetValue(slotId, out var p) && p.MemberTag != SlotConfig.ProxyTag ? p.ServerId : null;
    public Dictionary<string, string> ServersInUse() => _plans.Where(kv => kv.Value.ServerId is not null && kv.Value.MemberTag != SlotConfig.ProxyTag).ToDictionary(kv => kv.Key, kv => kv.Value.ServerId!);

    /// A move without a sing-box restart: a server with its own native core behind the slot's relay, or a sing-box-core server of the launch provider.
    /// A Naive server also needs the slots' DNS to answer IPv4 only (its exits refuse IPv6 destinations): the rules are fixed at launch, so otherwise the move waits for a restart.
    public bool CanMoveHot(SlotNode node) => node.Core is ProtocolCore.Hysteria or ProtocolCore.Xray ? _helpersAllowed() : node.Core == ProtocolCore.Naive ? _helpersAllowed() && _slotsAnswerIpv4Only : node.Core == ProtocolCore.SingBox && _providerTags.ContainsKey(node.Id);

    string Selector(string slotId) => SlotConfig.SelectorTag(slotId);

    /// The native core's own config for a slot helper (pure apart from the masking of the node).
    public JsonObject HelperConfig(SlotHelper helper, PlanNode node, List<string>? notes = null)
    {
        if (helper.Core == ProtocolCore.Hysteria) return HysteriaConfig.BuildUriClientConfig((node.Link ?? "").Trim(), node.Outbound, RuntimePlanner.ProxyHost, helper.RelayPort, helper.Username, helper.Password);
        if (helper.Core == ProtocolCore.Xray)
        {
            var pool = XrayOutboundPool.Build(new[] { _mask(node) });
            if (!pool.Contains(node.Id)) throw new ArgumentException(pool.Excluded.GetValueOrDefault(node.Id) is { Length: > 0 } reason ? reason : "сервер не подходит для Xray");
            var outbound = pool.Outbounds()[0];
            if (Desync.Take(outbound) is not null) notes?.Add(DesyncNote);   // packet tricks are a sing-box route option of the main path's server socket
            return SlotRuntime.XrayHelperConfig(helper, outbound);
        }
        if (helper.Core == ProtocolCore.Naive)
        {
            NaiveKey key;
            try { key = NaiveKey.Parse((node.Link ?? "").Trim()); }
            catch (NaiveKeyException e) { throw new ArgumentException("NaiveProxy запускается только из исходного ключа naive+https://. " + e.Message); }
            return key.HelperConfig(helper.RelayPort, helper.Username, helper.Password);
        }
        throw new ArgumentException($"no slot helper for {helper.Core}");
    }

    /// sing-box is up with these slot plans: start the helpers and pin every slot selector.
    public async Task StartAsync(Func<string, PlanNode?> nodeOf, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            foreach (var plan in _plans.Values.ToList())
            {
                ct.ThrowIfCancellationRequested(); var member = plan.MemberTag;
                if (plan.Note.Length > 0) Log?.Invoke($"[slots] {plan.SlotId}: {plan.Note}");
                if (plan.Helper is { } helper)
                {
                    var node = nodeOf(helper.NodeId);
                    if (node is null || !await StartHelperAsync(plan.SlotId, helper, node, ct))
                    {
                        member = SlotConfig.ProxyTag; HelperFailed?.Invoke(plan.SlotId, helper.NodeId);
                        Log?.Invoke($"[slots] {plan.SlotId}: helper did not start, the slot follows the main server");
                    }
                }
                await SelectAsync(plan.SlotId, member, ct);
                if (member != plan.MemberTag) _plans[plan.SlotId] = plan with { MemberTag = member, Helper = null };
            }
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    async Task<bool> StartHelperAsync(string slotId, SlotHelper helper, PlanNode node, CancellationToken ct)
    {
        var core = SlotRuntime.HelperCoreName(helper.Core); var notes = new List<string>(); JsonObject config;
        try { config = HelperConfig(helper, node, notes); }
        catch (ArgumentException e) { Log?.Invoke($"[slots] {slotId}: no {core} config ({e.Message})"); return false; }
        if (notes.Count > 0) Log?.Invoke($"[slots] {slotId}: маскировка: {string.Join("; ", notes.Distinct())}");
        Log?.Invoke($"[slots] {slotId}: starting {core} helper relay=127.0.0.1:{helper.RelayPort} node={node.Name}");
        try { _helpers[slotId] = await _session.StartSlotHelperAsync(helper.Core, slotId, config, helper.RelayPort, ct, helper.Core == ProtocolCore.Naive ? NaiveKey.Parse((node.Link ?? "").Trim()).Secrets() : null); return true; }
        catch (Exception e) when (e is SessionException or CoreExitedException or ReadinessTimeoutException or IOException or InvalidOperationException) { Log?.Invoke($"[slots] {slotId}: {core} helper failed: {e.Message}"); return false; }
    }

    async Task SelectAsync(string slotId, string member, CancellationToken ct)
    {
        try { await ConnectionSession.SelectOutboundAsync(_clashApiPort, Selector(slotId), member, ct, 4.0); Log?.Invoke($"[slots] {slotId}: {Selector(slotId)} -> {member} ok"); }
        catch (SessionException e) { Log?.Invoke($"[slots] {slotId}: {Selector(slotId)} -> {member} rejected: {e.Message}"); }
    }

    /// Moves one slot to `target` (null = follow the main server) without touching the main path. False when the slot is unknown or the server cannot be reached without a restart.
    public async Task<bool> MoveAsync(string slotId, SlotAssigned? target, CancellationToken ct = default)
    {
        if (!_plans.TryGetValue(slotId, out var plan) || plan.Relay is null || (target is not null && !CanMoveHot(target.Node))) return false;
        await _gate.WaitAsync(ct);
        try
        {
            if (_helpers.Remove(slotId, out var old)) await _session.StopSlotHelperAsync(old);
            string member = SlotConfig.ProxyTag; SlotHelper? helper = null; bool failed = false;
            if (target is not null && target.Node.Id != MainNodeId)
            {
                if (target.Node.Core == ProtocolCore.SingBox) member = _providerTags[target.Node.Id];
                else
                {
                    helper = plan.Relay.Helper(target.Node.Core, target.Node.Id);
                    if (await StartHelperAsync(slotId, helper, target.Plan, ct)) member = plan.Relay.Tag; else { helper = null; failed = true; }
                }
            }
            if (failed) HelperFailed?.Invoke(slotId, target!.Node.Id);
            await SelectAsync(slotId, member, ct);
            _plans[slotId] = plan with { MemberTag = member, Helper = helper, ServerId = target?.Node.Id, Note = "" };
        }
        finally { _gate.Release(); }
        Changed?.Invoke(); return true;
    }

    /// The session ended: the helpers died with it.
    public void Stop() { _plans.Clear(); _helpers.Clear(); Changed?.Invoke(); }
}
