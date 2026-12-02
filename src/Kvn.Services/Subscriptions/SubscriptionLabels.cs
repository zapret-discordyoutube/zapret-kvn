namespace Kvn.Services.Subscriptions;

/// The name a subscription is SHOWN under in the server list. Folders, sorting and the «Подписка» column all work on this text, so two subscriptions that happen to carry the same name used to fall into ONE
/// folder and one of them vanished from the list (owner 2026-12-02: two «vpnbot-xray», his own and a two-line test one, showed as one folder of 1482). The first subscription of a name keeps it; every later one with the
/// same name (compared without regard to case and surrounding blanks) gets « (2)», « (3)», … in the order of the library, which does not change when servers are refreshed. The stored names are not touched.
public static class SubscriptionLabels
{
    public static IReadOnlyDictionary<string, string> Unique(IEnumerable<(string Id, string Name)> subscriptions)
    {
        var shown = new Dictionary<string, string>(); var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var list = subscriptions.ToList();
        foreach (var (_, name) in list) taken.Add(name.Trim());   // every real name is taken, so a suffix never lands on another subscription's own name
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name) in list)
        {
            var plain = name.Trim(); string label = plain; int copy = Math.Max(1, seen.GetValueOrDefault(plain));
            if (used.Contains(plain)) { do { copy++; label = $"{plain} ({copy})"; } while (used.Contains(label) || taken.Contains(label)); }
            seen[plain] = copy; used.Add(label); shown[id] = label;
        }
        return shown;
    }
}
