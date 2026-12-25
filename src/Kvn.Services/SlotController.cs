using System.Text.Json.Nodes;
using Kvn.Cores;
using Kvn.Domain;
using Kvn.Slots;
namespace Kvn.Services;

public enum SlotPinOutcome { Saved, Moved, NeedsReconnect }

/// What the person does with the service slots (port of `set_service_slots`, `set_service_slot_pin` and `_youtube_slot_rescue` of `application/controller.py`): tick a service (the app WRITES the slot blocks into the active
/// sing-box JSON), pin a server for it, and the rescue of the YouTube slot when its cache cluster is dead. The pins themselves live in the settings; this class only decides and moves.
public sealed class SlotController(ConnectionService conn, RoutingConfig routing, Func<IReadOnlyList<SlotCandidate>> candidates, Action<string> log)
{
    DateTime? _lastRescue; readonly DateTime _clockStart = DateTime.UtcNow;

    /// The services on a server of their own in the active JSON.
    public HashSet<string> Enabled() => Modes().Where(kv => kv.Value == ServiceMode.Own).Select(kv => kv.Key).ToHashSet();

    /// What every service does in the active JSON (what the page shows).
    public Dictionary<string, ServiceMode> Modes() { var (doc, _, _) = routing.Load(); return doc is null ? new() : SlotConfig.Modes(doc, Catalog()); }
    /// The services this controller writes: the built-in ones and the programs the person added (`OwnApps`).
    public Func<IReadOnlyList<SlotSpec>> Catalog { get; set; } = () => SlotCatalog.BuiltIn;

    /// How the routing is set up, for the diagnostics (counts and kinds only); empty when the config cannot be read.
    public JsonObject Facts() { try { var (doc, _, _) = routing.Load(); return doc is null ? new() : RoutingFacts.Of(doc); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); } }

    /// Tick/untick services on servers of their own (the other services keep what they do).
    public string SetEnabled(IEnumerable<string> ids)
    {
        var modes = Modes().Where(kv => kv.Value != ServiceMode.Own).ToDictionary(kv => kv.Key, kv => kv.Value); foreach (var id in ids) modes[id] = ServiceMode.Own;
        return SetModes(modes);
    }

    /// Writes the services: the config is rewritten by the app itself (owner 2026-11-16: «the program put everything into the config itself»); "" when it went through, else the reason.
    public string SetModes(IReadOnlyDictionary<string, ServiceMode> modes)
    {
        var (doc, _, notice) = routing.Load(); if (doc is null) return "Конфиг sing-box не читается: " + notice;
        var wanted = modes.Where(kv => kv.Value != ServiceMode.Off).ToDictionary(kv => kv.Key, kv => kv.Value); var updated = SlotConfig.Apply(doc, wanted, Catalog());
        if (JsonNode.DeepEquals(updated, doc)) return "";
        log($"[slots] services: {(wanted.Count == 0 ? "none" : string.Join(", ", wanted.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value.ToString().ToLowerInvariant()}")))}");
        return Write(updated);
    }

    string Write(JsonObject updated)
    {
        try { routing.Edit(d => { foreach (var key in d.Select(kv => kv.Key).ToList()) d.Remove(key); foreach (var kv in updated) d[kv.Key] = kv.Value?.DeepClone(); }); }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { return e.Message; }
        return "";
    }

    /// The single AI service of 0.9.0-0.9.49 becomes the four AI services (`SlotConfig.MigrateLegacy`); its pin goes to all four. True when the config was moved.
    public bool MigrateLegacyAi(Func<Dictionary<string, string>> getPins, Action<Dictionary<string, string>> setPins)
    {
        var pins = getPins();
        if (pins.TryGetValue(SlotCatalog.LegacyAi, out var pin))
        {
            var moved = new Dictionary<string, string>(pins); moved.Remove(SlotCatalog.LegacyAi);
            if (pin.Length > 0) foreach (var id in SlotCatalog.AiSplit) moved.TryAdd(id, pin);
            setPins(moved);
        }
        var (doc, _, _) = routing.Load(); if (doc is null || !SlotConfig.HasLegacyAi(doc)) return false;
        var error = Write(SlotConfig.MigrateLegacy(doc));
        log(error.Length == 0 ? "[slots] the AI service is now four services (ChatGPT и Codex, Claude, Gemini, другие ИИ), each with the old setting" : "[slots] the AI service was not split: " + error);
        return error.Length == 0;
    }

    static IReadOnlySet<string> Keys(SlotNode n, ConnectionService conn) => SlotAssigner.DefaultHostKeys(n);

    /// A pin was set (`nodeId` empty = «Авто»). The settings already hold it; a running slot moves at once when it can without a restart, otherwise the connection must be restarted (`NeedsReconnect`).
    public async Task<SlotPinOutcome> ApplyPinAsync(string slotId, string nodeId, IReadOnlyDictionary<string, string> pins, CancellationToken ct = default)
    {
        if (nodeId.Length > 0) lock (conn.SlotFailed) { if (conn.SlotFailed.TryGetValue(slotId, out var set)) set.Remove(nodeId); }   // the user insists on this server: forget that it failed for the slot
        if (conn.Slots is not { } slots || !slots.ActiveSlots.Contains(slotId)) return SlotPinOutcome.Saved;
        var all = candidates(); var nodes = all.Select(ConnectionService.ToSlotNode).ToList(); var byId = nodes.ToDictionary(n => n.Id); var main = slots.MainNodeId;
        var others = slots.ServersInUse().Where(kv => kv.Key != slotId).Select(kv => kv.Value).ToHashSet();
        var reachable = nodes.Where(n => !others.Contains(n.Id) && slots.CanMoveHot(n)).ToList();
        // «Авто» avoids the other slots' machines; a pin is honoured as it is, even on a sibling entry.
        var apart = SlotAssigner.OffMachines(reachable, nodes, others.Cast<string?>().Append(main), n => Keys(n, conn)).Select(n => n.Id).ToHashSet();
        var pool = reachable.Where(n => n.Id == nodeId || apart.Contains(n.Id)).ToList();
        var failed = new Dictionary<string, HashSet<string>>(); lock (conn.SlotFailed) foreach (var kv in conn.SlotFailed) failed[kv.Key] = new HashSet<string>(kv.Value);
        var assignment = SlotAssigner.Assign(new[] { slotId }, pool, main, pins, failed, n => Keys(n, conn), conn.SlotAllowed(all))[0]; var target = assignment.Node;
        var pinned = nodeId.Length > 0 && byId.TryGetValue(nodeId, out var p) ? p : null;
        if (pinned is { IsAlive: false }) log($"[slots] {slotId}: закреплённый сервер не отвечает, выбран лучший");   // the pin stays saved and wins again once a check says the server is good (owner 2026-11-17)
        else if (nodeId.Length > 0 && (target is null || target.Id != nodeId) && nodeId != main) { log($"[slots] {slotId}: pinned server needs a restart of sing-box"); return SlotPinOutcome.NeedsReconnect; }   // not reachable without a restart, or another slot holds it
        if (nodeId == main) target = null;
        if (target?.Id == slots.ServerOf(slotId)) return SlotPinOutcome.Saved;   // already there: no helper restart
        var assigned = target is null ? null : new SlotAssigned(target, conn.SlotNodes![target.Id]);
        await slots.MoveAsync(slotId, assigned, ct); return SlotPinOutcome.Moved;
    }

    DateTime _lastTake = DateTime.MinValue;
    /// The tracker reports dead clusters every poll (2 s): with the YouTube slot ticked the slot owns the event (true: the main server is left alone) and its rescue is asked about again no sooner than every 10 s (the slot has
    /// its own cooldown; this keeps the log quiet). `allowed`: automatic switching is on; `notify`: the warning for the person.
    public bool TakeDeadClusters(IReadOnlyList<string> clusters, bool allowed, Action<string> notify)
    {
        if (conn.Slots is not { } slots || !slots.ActiveSlots.Contains(SlotCatalog.Youtube) || conn.SlotNodes is null) return false;
        if (DateTime.UtcNow - _lastTake < TimeSpan.FromSeconds(10)) return true;
        _lastTake = DateTime.UtcNow; var copy = clusters.ToList();
        _ = Task.Run(async () => { try { await YoutubeRescueAsync(copy, allowed, notify); } catch (Exception e) when (e is OperationCanceledException or Kvn.Cores.SessionException or IOException or InvalidOperationException) { } });
        return true;
    }

    /// A dead YouTube cache cluster with the YouTube slot ticked moves the slot, not the main server (docs/SERVICE_SLOTS.md phase 4). True when the slot took the event (the main smart switch then ignores it).
    /// `allowed`: the person switched automatic switching off, so the slot is not moved either (but the event is still the slot's: the main server must not be switched over a video that belongs to the slot).
    /// `notify`: the warning shown to the person.
    public async Task<bool> YoutubeRescueAsync(IReadOnlyList<string> deadClusters, bool allowed, Action<string> notify, CancellationToken ct = default)
    {
        if (conn.Slots is not { } slots || !slots.ActiveSlots.Contains(SlotCatalog.Youtube) || conn.SlotNodes is null) return false;
        if (!allowed) return true;
        var all = candidates(); var nodes = all.Select(ConnectionService.ToSlotNode).ToList(); var current = slots.ServerOf(SlotCatalog.Youtube);
        var other = slots.ServersInUse().Where(kv => kv.Key != SlotCatalog.Youtube).ToDictionary(kv => kv.Key, kv => kv.Value);
        var failed = new Dictionary<string, HashSet<string>>(); lock (conn.SlotFailed) foreach (var kv in conn.SlotFailed) failed[kv.Key] = new HashSet<string>(kv.Value);
        var now = (DateTime.UtcNow - _clockStart).TotalSeconds; double? last = _lastRescue is { } t ? (t - _clockStart).TotalSeconds : null;
        var decision = SlotRescue.YoutubeRescue(current, nodes, slots.MainNodeId, other, failed, n => slots.CanMoveHot(n), now, last, n => Keys(n, conn));
        if (!decision.Move)
        {
            if (decision.Reason.Length > 0) log($"[slots] youtube: кластер {string.Join(", ", deadClusters)} не отвечает, {decision.Reason}");
            return true;
        }
        if (current is not null) lock (conn.SlotFailed) { if (!conn.SlotFailed.TryGetValue(SlotCatalog.Youtube, out var set)) conn.SlotFailed[SlotCatalog.Youtube] = set = new(); set.Add(current); }   // the video died on this server
        var target = decision.Node is null ? null : new SlotAssigned(decision.Node, conn.SlotNodes[decision.Node.Id]);
        if (!await slots.MoveAsync(SlotCatalog.Youtube, target, ct)) return false;
        _lastRescue = DateTime.UtcNow;
        string Name(string? id) => id is null ? "основной сервер" : all.FirstOrDefault(c => c.Server.Id == id)?.Server.Name is { Length: > 0 } name ? name : "основной сервер";
        var oldName = Name(current); var newName = decision.Node is null ? "основной сервер" : Name(decision.Node.Id); var clusters = string.Join(", ", deadClusters);
        log($"[slots] youtube: кластер {clusters} не отвечает на {oldName}, слот YouTube -> {newName}");
        notify($"Видео YouTube не идёт через {oldName} (кластер {clusters} не отвечает) — YouTube переведён на {newName}, остальные программы не тронуты. Перезапустите видео: плеер держит ссылки мёртвого кластера");
        return true;
    }
}
