using Microsoft.UI.Xaml;
namespace Spike;
public partial class App : Application
{
    public static Window? Main;
    public App() { InitializeComponent(); UnhandledException += (_, e) => { try { System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "crash.txt"), e.Exception?.ToString() ?? e.Message); } catch { } e.Handled = true; Environment.Exit(1); }; }
    protected override void OnLaunched(LaunchActivatedEventArgs args) { Main = new MainWindow(); Main.Activate(); }
}
