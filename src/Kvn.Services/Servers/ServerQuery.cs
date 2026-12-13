namespace Kvn.Services.Servers;

/// What the list can be filtered and sorted by, read from a server once (so the rules do not depend on the view model).
public sealed record ServerFacts(string Name, string Source, string Country, string Protocol, string Core, string Server, string Address, bool Favorite, int Ping, double Speed)
{
    public string Value(GroupLevel level) => level switch { GroupLevel.Source => Source, GroupLevel.Country => Country, GroupLevel.Server => Server, GroupLevel.Protocol => Protocol, _ => Core };
}

/// Every condition is optional; an empty text means «any». `Status`: "" any, "alive" answered the last ping, "dead" timed out, "unknown" never measured.
public sealed record ServerFilter(string Text = "", string Source = "", string Country = "", string Protocol = "", string Core = "", bool FavoritesOnly = false, string Status = "")
{
    public bool IsEmpty => Text.Length == 0 && Source.Length == 0 && Country.Length == 0 && Protocol.Length == 0 && Core.Length == 0 && !FavoritesOnly && Status.Length == 0;

    public bool Matches(ServerFacts f)
    {
        if (FavoritesOnly && !f.Favorite) return false;
        if (Source.Length > 0 && f.Source != Source) return false;
        if (Country.Length > 0 && f.Country != Country) return false;
        if (Protocol.Length > 0 && f.Protocol != Protocol) return false;
        if (Core.Length > 0 && f.Core != Core) return false;
        if (Status.Length > 0 && StatusOf(f) != Status) return false;
        if (Text.Length > 0)
            foreach (var word in Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))   // every word must be found somewhere, in any order
                if (!(f.Name.Contains(word, StringComparison.OrdinalIgnoreCase) || f.Source.Contains(word, StringComparison.OrdinalIgnoreCase) || f.Protocol.Contains(word, StringComparison.OrdinalIgnoreCase)
                      || f.Core.Contains(word, StringComparison.OrdinalIgnoreCase) || f.Address.Contains(word, StringComparison.OrdinalIgnoreCase) || f.Country.Contains(word, StringComparison.OrdinalIgnoreCase))) return false;
        return true;
    }
    public static string StatusOf(ServerFacts f) => f.Ping <= 0 ? "unknown" : f.Ping >= 9999 ? "dead" : "alive";
}

/// One sort key: a column and a direction. Several keys sort one after another (the first decides, the next breaks ties).
public sealed record SortKey(string Column, bool Descending)
{
    public static readonly string[] Columns = { "name", "source", "country", "protocol", "core", "server", "ping", "speed", "favorite" };
    public static string Title(string column) => column switch { "name" => "Название", "source" => "Подписка", "country" => "Страна", "protocol" => "Протокол", "core" => "Ядро", "server" => "Сервер", "ping" => "Пинг", "speed" => "Скорость", _ => "Избранное" };
    /// The setting string: `ping,name-` (a trailing «-» means descending). Unknown columns are dropped.
    public static IReadOnlyList<SortKey> Parse(string? text) => (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.EndsWith('-') ? new SortKey(p[..^1], true) : new SortKey(p, false)).Where(k => Columns.Contains(k.Column)).GroupBy(k => k.Column).Select(g => g.First()).ToList();
    public static string Join(IEnumerable<SortKey> keys) => string.Join(",", keys.Select(k => k.Column + (k.Descending ? "-" : "")));

    /// A click on a column header (owner 2026-12-04, «Click = only this»): the list is sorted by that column alone, a second click on the same column turns it around. Before, the click pushed the earlier keys down
    /// as tie-breakers in their old direction, so a key nobody saw (name ▼ from some earlier click) reversed the order inside every country. With `add` (Ctrl+click) the column joins the keys instead: a new one goes
    /// last ascending, one already there turns around in its place. Several keys are also set in the «Вид» panel.
    public static IReadOnlyList<SortKey> Click(IReadOnlyList<SortKey> keys, string column, bool add)
    {
        if (!Columns.Contains(column)) return keys;
        int at = keys.ToList().FindIndex(k => k.Column == column);
        if (!add) return new[] { at == 0 ? new SortKey(column, !keys[0].Descending) : new SortKey(column, false) };
        var next = keys.ToList();
        if (at >= 0) next[at] = next[at] with { Descending = !next[at].Descending }; else next.Add(new SortKey(column, false));
        return next;
    }
}

public static class ServerSort
{
    /// Stable multi-key order. A server never measured (ping 0) goes last in the ascending order of ping and speed, a timed out one after the measured ones; ties end on the name.
    public static IEnumerable<T> Sort<T>(IEnumerable<T> items, Func<T, ServerFacts> facts, IReadOnlyList<SortKey> keys)
    {
        if (keys.Count == 0) return items;
        var comparer = Comparer<T>.Create((a, b) =>
        {
            var x = facts(a); var y = facts(b);
            foreach (var k in keys)
            {
                if (k.Column == "country" && KnownCountry(x.Country) != KnownCountry(y.Country)) return KnownCountry(x.Country) ? -1 : 1;   // a server without a country stays at the end in both directions
                if (k.Column == "speed" && (x.Speed > 0) != (y.Speed > 0)) return x.Speed > 0 ? -1 : 1;   // a server never measured (or that failed) stays at the end in both directions too
                int c = Compare(x, y, k.Column); if (c != 0) return k.Descending ? -c : c;
            }
            return string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase);
        });
        return items.OrderBy(i => i, comparer);   // OrderBy is stable
    }

    /// A two-letter code the name table knows; «—» (the list's mark for none), «?» and anything else are «no country».
    public static bool KnownCountry(string code) { var v = (code ?? "").Trim(); return v.Length == 2 && CountryNames.Title(v) != v.ToUpperInvariant(); }
    static int PingRank(int p) => p <= 0 ? 2 : p >= 9999 ? 1 : 0;
    static int Compare(ServerFacts x, ServerFacts y, string column) => column switch
    {
        // the country by the name the person reads («Великобритания» before «Германия»), not by the code behind the flag (DE before GB)
        "name" => Text(x.Name, y.Name), "source" => Text(x.Source, y.Source), "country" => Text(CountryNames.Title(x.Country), CountryNames.Title(y.Country)), "protocol" => Text(x.Protocol, y.Protocol), "core" => Text(x.Core, y.Core), "server" => Text(x.Server, y.Server),
        "ping" => PingRank(x.Ping) != PingRank(y.Ping) ? PingRank(x.Ping).CompareTo(PingRank(y.Ping)) : x.Ping.CompareTo(y.Ping),
        "speed" => (x.Speed <= 0).CompareTo(y.Speed <= 0) is var u and not 0 ? u : y.Speed.CompareTo(x.Speed),   // faster first when ascending
        "favorite" => y.Favorite.CompareTo(x.Favorite),
        _ => 0,
    };
    static int Text(string a, string b) => string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
}
