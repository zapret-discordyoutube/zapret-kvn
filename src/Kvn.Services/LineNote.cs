namespace Kvn.Services;

/// What the service says about where one of its lines leads (`egress_scope` and `note` in `zapret-server-ids`, vpnbot 2026-12-27). `ByHand`: the line has a Russian exit without any bypass, so YouTube or ChatGPT do not open there. For a person in Russia it is
/// the fastest one by the ping, and the app must never take it by itself: not after a failure, not for speed, not for a service. Only the person chooses it, and then the app does not leave it for speed. The same rules as Android `LineScopes`.
/// `Packets`: the exit of this NaiveProxy line takes UDP apart (`udp` = "uot2-own", 2026-12-29), so calls and games may go through it.
/// `RestartAt`: when the entry of the line restarts, unix seconds, 0 = not planned (`PlannedRestart`). `Drops`: the service sees that the line loses the connection to a part of the sites from time to time.
/// `FullAt`, `FullTo`: the server has no room since then (unix seconds, 0 = it has), and up to three server ids that have, with a space between them (`state` = "full", agreed 2026-12-31).
public sealed record LineNote(bool ByHand, string Short, string Full, bool Packets = false, long RestartAt = 0, bool Drops = false, long FullAt = 0, string FullTo = "")
{
    /// UDP over TCP version 2 of sing. Any other word is a protocol this app does not know, and the line stays without UDP.
    /// The word was "uot2" until 1.0.33: 1.0.32 and Android 0.7.40 know it and lead the packets through the connection of the downloads, where a call waits for seconds. The service never says the old word, so those versions stay without UDP.
    public const string UdpOverTcp = "uot2-own";

    public const string RussiaOnly = "ru_only";

    /// The note of a stored server; null = the service said nothing about it.
    public static LineNote? Of(StoredServer server, IReadOnlyList<StoredSubscription> subscriptions) =>
        subscriptions.FirstOrDefault(s => s.Id == server.SubscriptionId) is { } sub && sub.LineNotes.TryGetValue(sub.NameNow(server), out var note) ? note : null;
    public static DateTime? RestartOf(StoredServer server, IReadOnlyList<StoredSubscription> subscriptions) => Of(server, subscriptions) is { RestartAt: > 0 and var at } ? DateTimeOffset.FromUnixTimeSeconds(at).UtcDateTime : null;
    public static bool TakesPackets(StoredServer server, IReadOnlyList<StoredSubscription> subscriptions) => Of(server, subscriptions) is { Packets: true };
    public static bool OnlyByHand(StoredServer server, IReadOnlyList<StoredSubscription> subscriptions) => Of(server, subscriptions) is { ByHand: true };
}
