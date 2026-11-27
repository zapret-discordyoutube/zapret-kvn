#if WPF
using System.Windows;
#else
using Microsoft.UI.Xaml;
#endif
using Kvn.Ui.Pages;
namespace Kvn.Ui;
public sealed record Tab(string Key, string Title);
public sealed record NavItem(string Key, string Title, string Glyph, bool Footer = false, Tab[]? Tabs = null);
/// Information architecture of Dev 1: only pages that act on real data. Routing, masking, services and updates arrive with their real implementation.
public static class Nav
{
    public static readonly NavItem[] Items =
    {
        new("dashboard", "Главная", "\uE80F"),
        new("servers", "Серверы", "\uE774", false, new Tab[] { new("list", "Список"), new("subs", "Подписки") }),
        new("logs", "Журнал", "\uE9D9"),
        new("settings", "Настройки", "\uE713", true, new Tab[] { new("general", "Параметры"), new("about", "О программе") }),
    };
    public static FrameworkElement CreateLeaf(string key) => key switch
    {
        "dashboard" => new DashboardPage(), "list" => new ServersPage(), "subs" => new SubscriptionsPage(), "logs" => new LogsPage(),
        "general" => new SettingsPage(), "about" => new AboutPage(),
        _ => throw new ArgumentException(key),
    };
}
