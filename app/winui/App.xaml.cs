using Kvn.Ui;
using Microsoft.UI.Xaml;
using System.Security.Cryptography;
using System.Text;
namespace Spike;
public partial class App : Application
{
    public static Window? Main;
    static Mutex? _single; static EventWaitHandle? _show;
    /// The link this start was asked to open (`--link`, checked by the launcher and here again), and the box in memory through which a second start hands its link to the running copy: a link holds a personal key, so it never touches the disk.
    internal static string? StartLink; static System.IO.MemoryMappedFiles.MemoryMappedFile? _mailbox; const int MailboxBytes = 40000;
    static void WriteMailbox(string link) { var bytes = Encoding.UTF8.GetBytes(link); if (bytes.Length > MailboxBytes - 4) return; using var v = _mailbox!.CreateViewAccessor(); v.WriteArray(4, bytes, 0, bytes.Length); v.Write(0, bytes.Length); }
    static string? TakeMailbox()
    {
        if (_mailbox is null) return null; using var v = _mailbox.CreateViewAccessor(); int n = v.ReadInt32(0); if (n <= 0 || n > MailboxBytes - 4) return null;
        var bytes = new byte[n]; v.ReadArray(4, bytes, 0, n); v.WriteArray(4, new byte[n], 0, n); v.Write(0, 0); return Kvn.Swap.LinkSchemes.Safe(Encoding.UTF8.GetString(bytes));
    }
    public App() { InitializeComponent(); UnhandledException += (_, e) => { e.Handled = true; OnError(e.Exception ?? new InvalidOperationException(e.Message)); }; Kvn.Ui.UiQueue.Fault = OnError; }

    /// An exception of the window: one the framework caught in a XAML handler or a binding (UnhandledException), or one caught at the door of the window's queue (UiQueue: timers, posted work, the rest of an `async void` handler), which the framework would not catch. Until 1.0.3 each one closed the program, with no trace outside crash.txt; now it is written to the journal and to the reports and the
    /// program goes on (MainVM.NoteWindowError). It ends only when there is no window yet or the errors come in a flood.
    static void OnError(Exception error)
    {
        try { if (Main is MainWindow window && window.NoteError(error)) return; } catch (Exception) { }
        foreach (var dir in new[] { AppContext.BaseDirectory, System.IO.Path.GetTempPath() })   // Program Files is closed to a program without administrator rights
            try { System.IO.File.WriteAllText(System.IO.Path.Combine(dir, dir == AppContext.BaseDirectory ? "crash.txt" : "ZapretKVN-crash.txt"), CrashHeader() + error); break; } catch (Exception) { }
        System.Diagnostics.Process.GetCurrentProcess().Kill();   // not Environment.Exit: on the window thread it fails inside CoreMessaging.dll, and Windows then writes down that failure instead of the real one
    }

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
        StartLink = Kvn.Swap.LinkSchemes.Arguments(args.SkipWhile(a => a != Kvn.Swap.LinkSchemes.Switch).ToArray()) is { Length: 2 } l ? l[1] : null;
        if (args.Contains("--shot")) return true;
        var id = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(AppContext.BaseDirectory.TrimEnd('\\', '/').ToLowerInvariant())))[..16];
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\KvnNext-show-{id}"); _single = new Mutex(false, $@"Local\KvnNext-{id}");
        bool Own() { try { return _single.WaitOne(0); } catch (AbandonedMutexException) { return true; } }   // the previous copy was killed (Task Manager): its mutex is ours now
        _mailbox = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateOrOpen($@"Local\KvnNext-link-{id}", MailboxBytes);
        if (Own()) return true;
        if (StartLink is not null) WriteMailbox(StartLink);
        if (!args.Contains("--tray")) { ForegroundWindow.AllowAnyProcess(); try { _show.Set(); } catch { } }   /* hand the foreground right over BEFORE signalling: the person just started this copy, the running one may not raise its window without it */   // a login start in the tray stays silent, a hand start brings the window of the running copy forward
        for (int i = 0; i < 12; i++) { Thread.Sleep(250); if (Own()) { if (StartLink is not null && TakeMailbox() is null) StartLink = null; return true; } }   // the old copy may be closing right now; it may have taken the link before that
        return false;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var argv = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (!BecomePrimary(argv)) { System.Diagnostics.Process.GetCurrentProcess().Kill(); return; }   // the running copy has the word now. Environment.Exit on the window thread died inside CoreMessaging.dll (0xC0000602), so every second start was a crash in the Windows journal (12 PCs, 2026-12-22)
        Kvn.Core.WorkerPool.Widen(); Kvn.Ui.UiQueue.InstallContext(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
        Main = new MainWindow(); Main.Activate();
        if (_show is not null)
        {
            var wait = _show; var window = (MainWindow)Main;
            new Thread(() => { while (true) { try { wait.WaitOne(); } catch { return; } var link = TakeMailbox(); window.DispatcherQueue.Post(() => window.ShowFromSecondLaunch(link)); } }) { IsBackground = true, Name = "show-signal" }.Start();
        }
    }
}
