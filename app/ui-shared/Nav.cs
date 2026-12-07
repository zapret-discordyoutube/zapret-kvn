#if WPF
using System.Windows;
#else
using Microsoft.UI.Xaml;
#endif
using Kvn.Ui.Pages;
namespace Kvn.Ui;
public sealed record Tab(string Key, string Title);
public sealed record NavItem(string Key, string Title, string Glyph, bool Footer = false, Tab[]? Tabs = null);
/// Information architecture: only pages that act on real data. Routing, masking, services and updates arrive with their real implementation.
public static class Nav
{
    public static readonly NavItem[] Items =
    {
        new("dashboard", "Главная", "\uE80F"),
        new("programs", "Программы", "\uE71D"),
        new("servers", "Серверы", "\uE774", false, new Tab[] { new("list", "Список"), new("subs", "Подписки"), new("services", "Сервисы") }),
        new("routing", "Маршрутизация", "\uE8AB", false, new Tab[] { new("rules", "Правила"), new("structure", "Структура"), new("bypass", "Мимо TUN"), new("check", "Проверить сайт"), new("config", "Конфиг") }),
        new("zapret", "Zapret", "\uE72E", false, new Tab[] { new("run", "Обход"), new("presets", "Пресеты") }),
        new("masking", "Маскировка", "\uE928"),
        new("history", "История", "\uE81C"),
        new("logs", "Журнал", "\uE9D9"),
        new("diag", "Диагностика", "\uE8FB"),
        new("sharing", "Кто подключается", "\uE72D", true),
        new("updates", "Обновления", "\uE777", true),
        new("settings", "Настройки", "\uE713", true, new Tab[] { new("general", "Параметры"), new("about", "О программе"), new("aboutus", "О нас") }),
    };
    public static FrameworkElement CreateLeaf(string key) => key switch
    {
        "dashboard" => new DashboardPage(), "programs" => new ProgramsPage(), "list" => new ServersPage(), "subs" => new SubscriptionsPage(), "services" => new ServicesPage(), "structure" => new StructurePage(), "logs" => new LogsPage(), "run" => new ZapretPage(), "presets" => new ZapretPresetsPage(), "masking" => new MaskingPage(), "history" => new HistoryPage(), "rules" => new RulesPage(), "bypass" => new BypassPage(), "check" => new CheckPage(), "config" => new ConfigPage(),
        "general" => new SettingsPage(), "about" => new AboutPage(), "aboutus" => new AboutUsPage(), "updates" => new UpdatesPage(), "diag" => new DiagnosticsPage(), "sharing" => new SharingPage(),
        _ => throw new ArgumentException(key),
    };
}
