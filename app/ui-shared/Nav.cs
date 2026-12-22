#if WPF
using System.Windows;
#else
using Microsoft.UI.Xaml;
#endif
using Kvn.Ui.Pages;
namespace Kvn.Ui;
public sealed record Tab(string Key, string Title);
public sealed record NavItem(string Key, string Title, string Glyph, Tab[]? Tabs = null);
/// A line of the side menu: the page it opens (`servers/subs`), its name and icon there, and the group heading it stands under ("" = none, the first line).
public sealed record MenuLine(string Path, string Title, string Glyph, string Group);
/// Information architecture: only pages that act on real data. Routing, masking, services and updates arrive with their real implementation.
public static class Nav
{
    public static readonly NavItem[] Items =
    {
        new("dashboard", "Главная", "\uE80F"),
        new("servers", "Серверы", "\uE774", new Tab[] { new("list", "Список"), new("subs", "Подписки"), new("services", "Сервисы") }),
        new("programs", "Программы", "\uE71D"),
        new("share", "Раздать VPN", "\uE88A"),
        new("devices", "Устройства", "\uE8D7"),
        new("routing", "Маршрутизация", "\uE8AB", new Tab[] { new("rules", "Правила"), new("structure", "Структура"), new("bypass", "Мимо TUN"), new("check", "Проверить сайт"), new("config", "Конфиг") }),
        new("zapret", "Zapret", "\uE72E", new Tab[] { new("run", "Обход"), new("presets", "Пресеты") }),
        new("masking", "Маскировка", "\uE928"),
        new("history", "История", "\uE81C"),
        new("logs", "Журнал", "\uE9D9"),
        new("diag", "Диагностика", "\uE8FB"),
        new("sharing", "Кто подключается", "\uE72D"),
        new("updates", "Обновления", "\uE777"),
        new("settings", "Настройки", "\uE713", new Tab[] { new("general", "Параметры"), new("about", "О программе"), new("aboutus", "О нас") }),
    };
    /// The side menu, line by line (owner 2026-12-22: «чтобы все пункты открыты были»). EVERY page of `Items` stands here; the picture run stops when one is missing. No line for a section: its heading is the group.
    public static readonly MenuLine[] Menu =
    {
        new("dashboard", "Главная", "\uE80F", ""),
        new("servers/list", "Серверы", "\uE774", "Подключение"),
        new("servers/subs", "Подписки", "\uE71B", "Подключение"),
        new("servers/services", "Сервисы", "\uEA86", "Подключение"),
        new("programs", "Программы", "\uE71D", "Подключение"),
        new("share", "Раздать VPN", "\uE88A", "Подключение"),
        new("devices", "Устройства", "\uE8D7", "Подключение"),
        new("routing/rules", "Правила", "\uE9D5", "Маршрутизация"),
        new("routing/structure", "Структура", "\uE8A9", "Маршрутизация"),
        new("routing/bypass", "Мимо TUN", "\uE72A", "Маршрутизация"),
        new("routing/check", "Проверить сайт", "\uE773", "Маршрутизация"),
        new("routing/config", "Конфиг", "\uE943", "Маршрутизация"),
        new("zapret/run", "Zapret", "\uEA18", "Обход блокировок"),
        new("zapret/presets", "Пресеты", "\uE8F1", "Обход блокировок"),
        new("masking", "Маскировка", "\uE928", "Обход блокировок"),
        new("history", "История", "\uE81C", "Сведения"),
        new("logs", "Журнал", "\uE8A5", "Сведения"),
        new("diag", "Диагностика", "\uE9D9", "Сведения"),
        new("sharing", "Кто подключается", "\uE902", "Сведения"),
        new("updates", "Обновления", "\uE777", "Программа"),
        new("settings/general", "Настройки", "\uE713", "Программа"),
        new("settings/about", "О программе", "\uE946", "Программа"),
        new("settings/aboutus", "О нас", "\uE716", "Программа"),
    };
    public static FrameworkElement CreateLeaf(string key) => key switch
    {
        "dashboard" => new DashboardPage(), "programs" => new ProgramsPage(), "list" => new ServersPage(), "subs" => new SubscriptionsPage(), "services" => new ServicesPage(), "structure" => new StructurePage(), "logs" => new LogsPage(), "run" => new ZapretPage(), "presets" => new ZapretPresetsPage(), "masking" => new MaskingPage(), "history" => new HistoryPage(), "rules" => new RulesPage(), "bypass" => new BypassPage(), "check" => new CheckPage(), "config" => new ConfigPage(),
        "general" => new SettingsPage(), "about" => new AboutPage(), "aboutus" => new AboutUsPage(), "updates" => new UpdatesPage(), "diag" => new DiagnosticsPage(), "sharing" => new SharingPage(), "share" => new ShareVpnPage(), "devices" => new DevicesPage(),
        _ => throw new ArgumentException(key),
    };
}
