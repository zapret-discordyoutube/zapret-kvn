namespace Kvn.Core;

/// One keyboard shortcut of the app: the key (its `VirtualKey` name), whether Ctrl is held, what it does (the words the menus show).
public sealed record Hotkey(string Id, string Key, bool Ctrl, string Title)
{
    /// «Ctrl+R», «Del», «Esc»: the text the context menus and tooltips show beside the action.
    public string Text => (Ctrl ? "Ctrl+" : "") + (Key switch { "Delete" => "Del", "Escape" => "Esc", _ => Key });
}

/// The shortcuts of the app in ONE table (owner 2026-12-01: "let's add hotkeys ctrl r ctrl l etc., take it from v2rayN, and show them in the context menu"). The menus, the tooltips and the key handlers all read this table, so what a menu promises
/// is what the key does. The set follows v2rayN's server list (read from its source `ProfilesView.xaml.cs`): Enter connects, Ctrl+R checks the delay, Ctrl+T the speed, Ctrl+E the combined search (v2rayN: the mixed test, here «Найти рабочий»),
/// Ctrl+D the details of a server (v2rayN: edit), Del removes, Ctrl+C copies the link, Esc stops the checks; what v2rayN does not have and this app needs is added (Ctrl+F filter, Ctrl+B favourite, Ctrl+L journal, Ctrl+N add).
public static class Hotkeys
{
    public static readonly Hotkey Connect = new("connect", "Enter", false, "Подключиться"),
        Ping = new("ping", "R", true, "Проверить задержку"), Speed = new("speed", "T", true, "Проверить скорость"), FindWorking = new("find", "E", true, "Найти рабочий"),
        Details = new("details", "D", true, "Подробности"), Delete = new("delete", "Delete", false, "Удалить"), CopyLink = new("copy", "C", true, "Копировать ссылку"),
        Favorite = new("favorite", "B", true, "В избранное"), Filter = new("filter", "F", true, "Поиск по серверам"), Stop = new("stop", "Escape", false, "Остановить проверки"),
        Journal = new("journal", "L", true, "Журнал"), AddServer = new("add", "N", true, "Добавить сервер"), Search = new("search", "K", true, "Поиск по программе"), Paste = new("paste", "V", true, "Вставить ссылку");

    /// The shortcuts of the server list (the list has the keyboard focus).
    public static readonly IReadOnlyList<Hotkey> List = new[] { Connect, Ping, Speed, FindWorking, Details, Delete, CopyLink, Favorite, Filter, Stop };
    /// The shortcuts that work anywhere in the window.
    public static readonly IReadOnlyList<Hotkey> Global = new[] { Journal, AddServer, Search, Paste };
    public static IReadOnlyList<Hotkey> All { get; } = List.Concat(Global).ToList();

    /// The shortcut for a key press, or null. `key` is the `VirtualKey` name.
    public static Hotkey? Find(IEnumerable<Hotkey> among, string key, bool ctrl) => among.FirstOrDefault(h => h.Key == key && h.Ctrl == ctrl);
    /// «Проверить задержку (Ctrl+R)»: a tooltip with its shortcut.
    public static string Tip(string words, Hotkey h) => $"{words} ({h.Text})";
}
