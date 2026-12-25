namespace Kvn.Services;

/// How much of the load the service wants on each of its lines (vpnbot 2026-12-25): an integer 0..100 in the line's entry of `zapret-server-ids`. A quick latency check answers fast on an entry whose channel is full, so the choice
/// by latency alone led people exactly there. 0 = never taken by the app while another line works; among lines with a weight the choice is random in proportion to it, so that all apps do not move to one entry at once; a line
/// without the field is chosen as before. The choice of the person is never touched. The same rules as Android `LineWeights.kt`.
public static class LineWeights
{
    /// A line without the field beside lines with one.
    const int Ordinary = 100;

    /// The weight of a stored server; null = the service said nothing about it.
    public static int? Of(StoredServer server, IReadOnlyList<StoredSubscription> subscriptions) =>
        subscriptions.FirstOrDefault(s => s.Id == server.SubscriptionId) is { } sub && sub.LineWeights.TryGetValue(server.ProviderName, out var weight) ? weight : null;

    /// One draw: the given order when no line has a weight above 0, otherwise a random order in which every line comes first with a chance of its weight over the sum (Efraimidis–Spirakis: sort by -ln(u)/w). The full ones are last.
    public static List<T> Draw<T>(IReadOnlyList<T> items, Func<T, int?> weight, Random? rng = null)
    {
        var open = items.Where(i => weight(i) != 0).ToList(); var full = items.Where(i => weight(i) == 0);
        if (open.Any(i => weight(i) > 0)) { rng ??= Random.Shared; open = open.Select(i => (i, Key: -Math.Log(Math.Max(1e-12, rng.NextDouble())) / (weight(i) ?? Ordinary))).OrderBy(x => x.Key).Select(x => x.i).ToList(); }
        return open.Concat(full).ToList();
    }
}
