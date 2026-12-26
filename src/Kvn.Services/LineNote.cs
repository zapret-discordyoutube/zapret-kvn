namespace Kvn.Services;

/// What the service says about where one of its lines leads (`egress_scope` and `note` in `zapret-server-ids`, vpnbot 2026-12-27). `ByHand`: the line has a Russian exit without any bypass, so YouTube or ChatGPT do not open there. For a person in Russia it is
/// the fastest one by the ping, and the app must never take it by itself: not after a failure, not for speed, not for a service. Only the person chooses it, and then the app does not leave it for speed. The same rules as Android `LineScopes`.
public sealed record LineNote(bool ByHand, string Short, string Full)
{
    public const string RussiaOnly = "ru_only";

    /// The note of a stored server; null = the service said nothing about it.
    public static LineNote? Of(StoredServer server, IReadOnlyList<StoredSubscription> subscriptions) =>
        subscriptions.FirstOrDefault(s => s.Id == server.SubscriptionId) is { } sub && sub.LineNotes.TryGetValue(server.ProviderName, out var note) ? note : null;
    public static bool OnlyByHand(StoredServer server, IReadOnlyList<StoredSubscription> subscriptions) => Of(server, subscriptions) is { ByHand: true };
}
