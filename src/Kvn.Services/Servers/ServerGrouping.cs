namespace Kvn.Services.Servers;

/// What a server list can be grouped by. The user picks the order of the levels (owner 2026-11-28: "group, filter and sort however they want").
public enum GroupLevel { Source, Country, Server, Protocol, Core }

public static class GroupLevels
{
    public static string Title(GroupLevel l) => l switch { GroupLevel.Source => "Подписка", GroupLevel.Country => "Страна", GroupLevel.Server => "Сервер", GroupLevel.Protocol => "Протокол", _ => "Ядро" };
    public static string Code(GroupLevel l) => l switch { GroupLevel.Source => "source", GroupLevel.Country => "country", GroupLevel.Server => "server", GroupLevel.Protocol => "type", _ => "core" };
    public const int Max = 4;
    /// The setting string: levels joined by «+» (`country+type`); empty = no groups. Unknown, repeated or too many levels are dropped, never an error: a setting must always give a list.
    public static IReadOnlyList<GroupLevel> Parse(string? text)
    {
        var result = new List<GroupLevel>();
        foreach (var part in (text ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Enum.GetValues<GroupLevel>().Cast<GroupLevel?>().FirstOrDefault(l => Code(l!.Value) == part.ToLowerInvariant()) is { } level && !result.Contains(level) && result.Count < Max) result.Add(level);
        return result;
    }
    public static string Join(IEnumerable<GroupLevel> levels) => string.Join("+", levels.Select(Code));
    /// The old single mode of the first Dev builds: 0 none, 1 by subscription, 2 by country, 3 by protocol.
    public static string FromLegacy(int mode) => mode switch { 1 => "source", 2 => "country", 3 => "type", _ => "" };
}

/// One group in the tree: its path (stable key for collapsing), the level it belongs to, its value, the count of servers beneath it, and either child groups or the servers themselves.
public sealed class GroupNode<T>
{
    public string Path { get; init; } = ""; public GroupLevel Level { get; init; } public string Value { get; init; } = ""; public int Depth { get; init; } public int Count { get; set; }
    public List<GroupNode<T>> Children { get; } = new(); public List<T> Items { get; } = new();
}

/// The grouping itself: pure, generic over the item, keeps the order of the items it is given (the caller sorts first). With `smart` on, a level whose servers all share ONE value is skipped
/// (no «VLESS · 72» under every country when the whole list is VLESS), decided separately inside every group.
public static class ServerGrouping
{
    public static GroupNode<T> Build<T>(IReadOnlyList<T> items, IReadOnlyList<GroupLevel> levels, bool smart, Func<T, GroupLevel, string> valueOf)
    {
        var root = new GroupNode<T> { Path = "", Value = "", Depth = -1, Count = items.Count };
        Fill(root, items, levels, 0, smart, valueOf); return root;
    }

    static void Fill<T>(GroupNode<T> parent, IReadOnlyList<T> items, IReadOnlyList<GroupLevel> levels, int from, bool smart, Func<T, GroupLevel, string> valueOf)
    {
        int at = from;
        if (smart) while (at < levels.Count && items.Select(i => valueOf(i, levels[at])).Distinct(StringComparer.Ordinal).Count() <= 1) at++;
        if (at >= levels.Count) { parent.Items.AddRange(items); return; }
        var level = levels[at];
        var groups = items.GroupBy(i => valueOf(i, level), StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        foreach (var g in groups)
        {
            var node = new GroupNode<T> { Path = parent.Path + "/" + level + ":" + g.Key, Level = level, Value = g.Key, Depth = parent.Depth + 1, Count = g.Count() };
            parent.Children.Add(node); Fill(node, g.ToList(), levels, at + 1, smart, valueOf);
        }
    }

    /// The tree as the table shows it: a header row per group (with its depth), then its children or servers, unless the group is collapsed.
    public static IEnumerable<(GroupNode<T>? Header, T? Item, int Depth)> Flatten<T>(GroupNode<T> root, ISet<string> collapsed)
    {
        foreach (var item in root.Items) yield return (null, item, root.Depth + 1);
        foreach (var child in root.Children)
        {
            yield return (child, default, child.Depth);
            if (collapsed.Contains(child.Path)) continue;
            foreach (var row in Flatten(child, collapsed)) yield return row;
        }
    }
}
