#if WPF
using System.Windows;
#else
using Microsoft.UI.Xaml;
#endif
using Kvn.Ui.Pages;
namespace Kvn.Ui;
public sealed record Tab(string Key, string Title);
/// `Group`: the small heading the item sits under in the side menu (owner 2026-12-21: «группы с заголовками», «можно свернуть до иконок», «иконки обязательно»); `Footer`: below the separator at the end.
public sealed record NavItem(string Key, string Title, string Glyph, bool Footer = false, Tab[]? Tabs = null, string Group = "");
/// Information architecture: only pages that act on real data. Routing, masking, services and updates arrive with their real implementation.
public static class Nav
{
    public static readonly NavItem[] Items =
    {
        new("dashboard", "Главная", "\uE80F"),
        new("servers", "Серверы", "\uE774", false, new Tab[] { new("list", "Список"), new("subs", "Подписки"), new("services", "Сервисы") }, "Подключение"),
        new("programs", "Программы", "\uE71D", false, null, "Подключение"),
        new("share", "Раздать VPN", "\uE88A", false, null, "Подключение"),
        new("routing", "Маршрутизация", "\uE8AB", false, new Tab[] { new("rules", "Правила"), new("structure", "Структура"), new("bypass", "Мимо TUN"), new("check", "Проверить сайт"), new("config", "Конфиг") }, "Сеть"),
        new("zapret", "Zapret", "\uE72E", false, new Tab[] { new("run", "Обход"), new("presets", "Пресеты") }, "Сеть"),
        new("masking", "Маскировка", "\uE928", false, null, "Сеть"),
        new("history", "История", "\uE81C", false, null, "Сведения"),
        new("logs", "Журнал", "\uE9D9", false, null, "Сведения"),
        new("diag", "Диагностика", "\uE8FB", false, null, "Сведения"),
        new("sharing", "Кто подключается", "\uE72D", false, null, "Сведения"),
        new("updates", "Обновления", "\uE777", true),
        new("settings", "Настройки", "\uE713", true, new Tab[] { new("general", "Параметры"), new("about", "О программе"), new("aboutus", "О нас") }),
    };
    public static FrameworkElement CreateLeaf(string key) => key switch
    {
        "dashboard" => new DashboardPage(), "programs" => new ProgramsPage(), "list" => new ServersPage(), "subs" => new SubscriptionsPage(), "services" => new ServicesPage(), "structure" => new StructurePage(), "logs" => new LogsPage(), "run" => new ZapretPage(), "presets" => new ZapretPresetsPage(), "masking" => new MaskingPage(), "history" => new HistoryPage(), "rules" => new RulesPage(), "bypass" => new BypassPage(), "check" => new CheckPage(), "config" => new ConfigPage(),
        "general" => new SettingsPage(), "about" => new AboutPage(), "aboutus" => new AboutUsPage(), "updates" => new UpdatesPage(), "diag" => new DiagnosticsPage(), "sharing" => new SharingPage(), "share" => new ShareVpnPage(),
        _ => throw new ArgumentException(key),
    };
}
