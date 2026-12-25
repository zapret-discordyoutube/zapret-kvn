using Kvn.Domain;
namespace Kvn.Slots;

/// What the assigner knows about a server (the fields of the profile `Node` that the choice reads). `IsAlive`: the last check's verdict (null = never checked).
public sealed record SlotNode(string Id, string Server, ProtocolCore Core, bool? IsAlive = null, double? SpeedMbps = null, int? PingMs = null, int SortOrder = 0, bool Full = false)
{
    /// AWG has no slot helper yet: the page lists only the other servers. NaiveProxy carries a slot since 0.9.7 (owner 2026-12-03, parity with Android 0.6.85): its own naive.exe behind the slot relay.
    public bool SlotCapable => Core is not ProtocolCore.Amnezia;
}

public sealed record SlotAssignment(string SlotId, SlotNode? Node, bool Pinned = false, string Reason = "");

/// Which server each ticked slot uses (port of `slots/assigner.py` and `slots/rescue.py`; docs/SERVICE_SLOTS.md "Phase 3 plan"). Order of choice for a slot: the user's pin while that server exists, has not just failed
/// for the slot and did not fail its last check (owner 2026-11-17: "the program should choose the best server on its own, even if the user explicitly selected another one, if the server selected by the user is bad";
/// the pin stays saved and wins again once the server is good); otherwise the best server of the pool that the main server and the slots before it do not use (owner 2026-11-14: separate servers per service while the
/// pool allows); otherwise the main server (the slot follows `proxy`). A full line (`LineWeights`: the service wants no new people there) is never given by «Авто». "Best" = measured alive first, then the faster speed test, then the lower ping; AWG servers are skipped.
/// A "server" here is the machine, not the list entry: one provider machine often comes as several entries (VLESS gRPC, VLESS WS, Hysteria2 ... with their own host names). Entries whose host keys meet count as
/// one server, so a slot never sits on the main server's machine or another slot's machine through a sibling entry. A pin is still honoured as it is.
public static class SlotAssigner
{
    /// The host name only (no DNS): an entry without a server is its own machine.
    public static IReadOnlySet<string> DefaultHostKeys(SlotNode node)
    {
        var host = (node.Server ?? "").Trim().ToLowerInvariant().Trim('[', ']');
        return new HashSet<string> { host.Length > 0 ? host : "id:" + node.Id };
    }

    /// `candidates` without the entries on the machines of `nodeIds` (looked up in the full list `nodes`).
    public static List<SlotNode> OffMachines(IEnumerable<SlotNode> candidates, IEnumerable<SlotNode> nodes, IEnumerable<string?> nodeIds, Func<SlotNode, IReadOnlySet<string>>? hostKeys = null)
    {
        hostKeys ??= DefaultHostKeys; var wanted = nodeIds.Where(i => !string.IsNullOrEmpty(i)).ToHashSet(); var blocked = new HashSet<string>();
        foreach (var n in nodes) if (wanted.Contains(n.Id)) blocked.UnionWith(hostKeys(n));
        return candidates.Where(n => wanted.Contains(n.Id) || !hostKeys(n).Overlaps(blocked)).ToList();
    }

    // (alive, -speed, ping, sort order, id): the smallest wins
    static (int, double, double, int, string) Rank(SlotNode n) => (n.IsAlive == true ? 0 : n.IsAlive == false ? 2 : 1, -(n.SpeedMbps ?? 0.0), n.PingMs is > 0 ? n.PingMs.Value : 1_000_000, n.SortOrder, n.Id);
    static int CompareRank(SlotNode a, SlotNode b)
    {
        var (a1, a2, a3, a4, a5) = Rank(a); var (b1, b2, b3, b4, b5) = Rank(b);
        int c = a1.CompareTo(b1); if (c != 0) return c; c = a2.CompareTo(b2); if (c != 0) return c; c = a3.CompareTo(b3); if (c != 0) return c; c = a4.CompareTo(b4); if (c != 0) return c;
        return string.CompareOrdinal(a5, b5);
    }

    /// `allowed`: which servers «Авто» may give a slot (owner 2026-12-18: a country for a service, «к серверам которой он будет выбирать рабочий сервер»); a pin is honoured as it is.
    public static List<SlotAssignment> Assign(IEnumerable<string> slotIds, IEnumerable<SlotNode> pool, string? mainNodeId, IReadOnlyDictionary<string, string> pins, IReadOnlyDictionary<string, HashSet<string>>? failed = null, Func<SlotNode, IReadOnlySet<string>>? hostKeys = null, Func<string, SlotNode, bool>? allowed = null)
    {
        hostKeys ??= DefaultHostKeys; var all = pool.ToList(); var keys = new Dictionary<string, IReadOnlySet<string>>(); foreach (var n in all) keys[n.Id] = hostKeys(n);
        var takenHosts = new HashSet<string>(); var used = new HashSet<string>();
        void Take(string? id) { if (!string.IsNullOrEmpty(id)) { used.Add(id); if (keys.TryGetValue(id, out var k)) takenHosts.UnionWith(k); } }
        var nodes = all.Where(n => n.SlotCapable).ToList(); var awg = all.Where(n => !n.SlotCapable).Select(n => n.Id).ToHashSet(); var byId = nodes.ToDictionary(n => n.Id);
        failed ??= new Dictionary<string, HashSet<string>>(); Take(mainNodeId);
        var ids = slotIds.ToList();
        HashSet<string> Bad(string slot) => failed.TryGetValue(slot, out var s) ? s : new HashSet<string>();
        string? PinOf(string slot) => pins.TryGetValue(slot, out var p) ? p : null;
        bool PinGood(string slot, string? pin) => !string.IsNullOrEmpty(pin) && byId.TryGetValue(pin, out var n) && !Bad(slot).Contains(pin) && n.IsAlive != false;
        // Pins are reserved first: a slot on «Авто» earlier in the order must not take another slot's pinned server.
        foreach (var slot in ids) { var pin = PinOf(slot); if (PinGood(slot, pin)) Take(pin); }
        var result = new List<SlotAssignment>();
        foreach (var slot in ids)
        {
            var bad = Bad(slot); var pin = PinOf(slot);
            if (PinGood(slot, pin)) { result.Add(new SlotAssignment(slot, byId[pin!], Pinned: true)); continue; }
            string reason = "";
            if (!string.IsNullOrEmpty(pin) && awg.Contains(pin)) reason = "серверы AmneziaWG для сервисов пока не поддерживаются";
            else if (!string.IsNullOrEmpty(pin) && !byId.ContainsKey(pin)) reason = "закреплённого сервера нет в списке";
            else if (!string.IsNullOrEmpty(pin)) reason = "закреплённый сервер не отвечал";
            var free = nodes.Where(n => !used.Contains(n.Id) && !bad.Contains(n.Id) && n.IsAlive != false && !n.Full && !keys[n.Id].Overlaps(takenHosts) && (allowed?.Invoke(slot, n) ?? true)).ToList();
            if (free.Count > 0)
            {
                var choice = free[0]; foreach (var n in free.Skip(1)) if (CompareRank(n, choice) < 0) choice = n;
                Take(choice.Id); result.Add(new SlotAssignment(slot, choice, Reason: reason));
            }
            else result.Add(new SlotAssignment(slot, null, Reason: reason.Length > 0 ? reason : allowed is not null && nodes.Any(n => !allowed(slot, n)) ? "свободного сервера выбранной страны нет, как у основного" : "свободного сервера нет, как у основного"));
        }
        return result;
    }
}

public sealed record RescueDecision(bool Move, SlotNode? Node = null, string Reason = "");

/// YouTube slot rescue (port of `slots/rescue.py`): with the YouTube slot ticked, a dead YouTube cache cluster moves the YouTube SLOT, not the main server (Android: YoutubeSlotSwitchHost): the cluster is picked by the
/// address the request leaves from, so another server gets another cluster, and every other app stays where it is. The server the video died on is remembered for the slot; the move goes to the best free server that can be
/// reached without restarting sing-box; one move per cooldown, so a cluster that is dead everywhere does not walk the whole list. Sibling entries of the machine the video died on (and of the main server's and the
/// other slots' machines) are not a move: same machine, same address, same cluster.
public static class SlotRescue
{
    public const double CooldownSeconds = 90.0;

    public static RescueDecision YoutubeRescue(string? currentId, IEnumerable<SlotNode> nodes, string? mainNodeId, IReadOnlyDictionary<string, string> otherSlots, IReadOnlyDictionary<string, HashSet<string>> failed,
        Func<SlotNode, bool> reachable, double now, double? lastMoveAt, Func<SlotNode, IReadOnlySet<string>>? hostKeys = null)
    {
        hostKeys ??= SlotAssigner.DefaultHostKeys;
        if (lastMoveAt is { } last && now - last < CooldownSeconds) return new RescueDecision(false, Reason: "слот YouTube недавно менял сервер");
        var bad = failed.TryGetValue(SlotCatalog.Youtube, out var f) ? new HashSet<string>(f) : new HashSet<string>(); if (!string.IsNullOrEmpty(currentId)) bad.Add(currentId);
        var list = nodes.ToList(); var taken = otherSlots.Values.ToHashSet();
        var pool = list.Where(n => !taken.Contains(n.Id) && reachable(n)).ToList();
        // The ids themselves stay in the pool: Assign skips the main server and the failed ones by id.
        pool = SlotAssigner.OffMachines(pool, list, new[] { mainNodeId }.Concat(taken).Concat(bad), hostKeys);
        var choice = SlotAssigner.Assign(new[] { SlotCatalog.Youtube }, pool, mainNodeId, new Dictionary<string, string>(), new Dictionary<string, HashSet<string>> { [SlotCatalog.Youtube] = bad }, hostKeys)[0];
        if (choice.Node is null)
        {
            // No free server of its own: the slot goes back to following the main server.
            if (!string.IsNullOrEmpty(currentId) && currentId != mainNodeId) return new RescueDecision(true, null, "свободного сервера нет, слот YouTube идёт через основной");
            return new RescueDecision(false, Reason: "свободного сервера для YouTube нет");
        }
        return new RescueDecision(true, choice.Node);
    }
}
