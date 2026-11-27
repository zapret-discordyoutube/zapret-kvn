#if WPF
using System.Windows;
#else
using Microsoft.UI.Xaml;
#endif
using Kvn.Ui.Pages;
namespace Kvn.Ui;
public sealed record Tab(string Key, string Title);
public sealed record NavItem(string Key, string Title, string Glyph, bool Footer = false, Tab[]? Tabs = null);
/// Information architecture: six destinations, tabs where pages belong together (nothing dropped, just grouped).
public static class Nav
{
    public static readonly NavItem[] Items =
    {
        new("dashboard", "Главная", ""),
        new("servers", "Серверы", "", false, new Tab[] { new("list", "Список"), new("subs", "Подписки"), new("services", "Сервисы") }),
        new("routing", "Маршруты", ""),
        new("zapret", "Маскировка", ""),
        new("activity", "Активность", "", false, new Tab[] { new("history", "История"), new("logs", "Журнал"), new("clients", "Устройства") }),
        new("settings", "Настройки", "", true, new Tab[] { new("general", "Параметры"), new("updates", "Обновления"), new("about", "О проекте"), new("aboutus", "О нас") }),
    };
    public static FrameworkElement CreateLeaf(string key) => key switch
    {
        "dashboard" => new DashboardPage(), "list" => new ServersPage(), "subs" => new SubscriptionsPage(), "services" => new ServicesPage(),
        "routing" => new RoutingPage(), "zapret" => new ZapretPage(), "history" => new HistoryPage(), "logs" => new LogsPage(), "clients" => new SharingPage(),
        "general" => new SettingsPage(), "updates" => new UpdatesPage(), "about" => new AboutPage(), "aboutus" => new AboutUsPage(),
        _ => throw new ArgumentException(key),
    };
}
