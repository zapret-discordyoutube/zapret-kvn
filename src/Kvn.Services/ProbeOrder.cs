namespace Kvn.Services;

/// The ORDER in which servers are checked (owner 2026-11-29: «random checks in random order», a filter must not see a pattern). The order is random, and two servers of the same entry (the second label of the entry's host name,
/// `<id>.<entry>.<zone>`) are never checked one right after the other while any other entry is waiting: servers of one entry sit behind one address block, and a burst of probes to it is exactly what stands out.
public static class ProbeOrder
{
    /// `r457.timentry.zone.com` -> `timentry`; a name with fewer labels (an address, a short name) is its own entry.
    public static string EntryOf(string host)
    {
        host = (host ?? "").Trim().Trim('[', ']').ToLowerInvariant(); if (host.Length == 0 || System.Net.IPAddress.TryParse(host, out _)) return host;
        var parts = host.Split('.'); return parts.Length >= 3 ? parts[1] : host;
    }

    /// Random order, entries interleaved: the entries are shuffled, each entry's servers are shuffled, then one server of each entry in turn. `rng` is a parameter only so that a test can fix the order.
    public static List<T> Spread<T>(IEnumerable<T> items, Func<T, string> hostOf, Random? rng = null)
    {
        rng ??= Random.Shared;
        var groups = items.GroupBy(i => EntryOf(hostOf(i))).Select(g => new Queue<T>(g.OrderBy(_ => rng.Next()))).ToList(); var result = new List<T>(); int last = -1;
        // one server at a time from a randomly chosen entry that keeps an arrangement without neighbours of one entry possible (the classic «reorganise so that no two equal are adjacent» test: after the pick, no entry may hold more than
        // half of what is left, and the one just used may hold at most half rounded down); when no arrangement exists (one entry has over half of everything) the rest of that entry simply follows each other
        bool Feasible(int pick)
        {
            int total = groups.Sum(g => g.Count) - 1; if (total <= 0) return true;
            for (int i = 0; i < groups.Count; i++) { int c = groups[i].Count - (i == pick ? 1 : 0); if (c > (i == pick ? total / 2 : (total + 1) / 2)) return false; }
            return true;
        }
        while (groups.Any(g => g.Count > 0))
        {
            var candidates = Enumerable.Range(0, groups.Count).Where(i => groups[i].Count > 0 && i != last).ToList();
            var ok = candidates.Where(Feasible).ToList(); if (ok.Count == 0) ok = candidates.Count > 0 ? candidates : Enumerable.Range(0, groups.Count).Where(i => groups[i].Count > 0).ToList();
            int pick = ok[rng.Next(ok.Count)]; result.Add(groups[pick].Dequeue()); last = pick;
        }
        return result;
    }
}
