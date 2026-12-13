using Microsoft.UI.Xaml;
using System.Security.Cryptography;
using System.Text;
namespace Spike;
public partial class App : Application
{
    public static Window? Main;
    static Mutex? _single; static EventWaitHandle? _show;
    public App() { InitializeComponent(); UnhandledException += (_, e) => { try { System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "crash.txt"), CrashHeader() + (e.Exception?.ToString() ?? e.Message)); } catch { } e.Handled = true; Environment.Exit(1); }; }

    /// The first line of crash.txt: the version, the time and the Windows build. A user's crash file once carried only the stack, and the build had to be
    /// guessed from it (2026-12-13: a 0.9.2-0.9.9 start crash fixed long before); owner: put the version in the file.
    static string CrashHeader()
    {
        string version; try { version = Kvn.Services.Updates.UpdateSettings.InstalledVersion(); } catch { version = "?"; }
        return $"Zapret KVN {version} · {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} · {Environment.OSVersion.VersionString}{Environment.NewLine}";
    }

    /// ONE running copy per installation. Without it a second start (the login autostart in the tray plus a hand start, or a restart while the old copy was still closing) ran a second program with its own cores
    /// fighting the first for the same local ports, and the owner got a pair of copies and a connection that failed. The second start only tells the first one to show its window and ends; a start that comes
    /// while the old copy is still closing waits a few seconds for it. Screenshot runs (`--shot`) and the installer's own checks are not touched. The name carries the install folder, so two different installations can still run side by side.
    static bool BecomePrimary(string[] args)
    {
        if (args.Contains("--shot")) return true;
        var id = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(AppContext.BaseDirectory.TrimEnd('\\', '/').ToLowerInvariant())))[..16];
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\KvnNext-show-{id}"); _single = new Mutex(false, $@"Local\KvnNext-{id}");
        bool Own() { try { return _single.WaitOne(0); } catch (AbandonedMutexException) { return true; } }   // the previous copy was killed (Task Manager): its mutex is ours now
        if (Own()) return true;
        if (!args.Contains("--tray")) { ForegroundWindow.AllowAnyProcess(); try { _show.Set(); } catch { } }   /* hand the foreground right over BEFORE signalling: the person just started this copy, the running one may not raise its window without it */   // a login start in the tray stays silent, a hand start brings the window of the running copy forward
        for (int i = 0; i < 12; i++) { Thread.Sleep(250); if (Own()) return true; }   // the old copy may be closing right now
        return false;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var argv = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (!BecomePrimary(argv)) { Environment.Exit(0); return; }
        Main = new MainWindow(); Main.Activate();
        if (_show is not null)
        {
            var wait = _show; var window = (MainWindow)Main;
            new Thread(() => { while (true) { try { wait.WaitOne(); } catch { return; } window.DispatcherQueue.TryEnqueue(window.ShowFromSecondLaunch); } }) { IsBackground = true, Name = "show-signal" }.Start();
        }
    }
}
