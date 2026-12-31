using Kvn.Core; using Kvn.Ui; using Kvn.Tray;
using Microsoft.UI.Xaml; using Microsoft.UI.Xaml.Controls; using Microsoft.UI.Xaml.Input; using Microsoft.UI.Xaml.Media;
using Windows.Foundation; using Windows.Graphics; using Windows.Graphics.Imaging; using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;
namespace Spike;

public sealed partial class MainWindow : Window
{
    readonly Stack<string> _back = new(); bool _goingBack;
    readonly MainVM _vm; readonly Dictionary<string, FrameworkElement> _pages = new(); readonly TrayIcon _tray = new(); bool _exiting; string _key = "";
    readonly string[] _args = Environment.GetCommandLineArgs();
    string? Arg(string n) { int i = Array.IndexOf(_args, n); return i >= 0 && i + 1 < _args.Length ? _args[i + 1] : null; }
    public Grid RootGrid => Root;

    public MainWindow()
    {
        InitializeComponent(); Title = "Zapret KVN";
        SessionEndHook.Attach(WinRT.Interop.WindowNative.GetWindowHandle(this), () => _vm?.OnWindowsSessionEnd()); try { AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "ZapretKVN.ico")); } catch { } VersionText.Text = "v" + MainVM.Version; try { TitleLogo.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "logo-48.png"))); } catch { } AppWindow.Resize(new SizeInt32(1320, 860));
        _vm = new MainVM(a => DispatcherQueue.Post(() => Guarded(a)), Arg("--shot") == null); _vm.Dialogs = new Dlg(this); _vm.Share.Hotspot = new WindowsHotspot(); if (Arg("--shot") == null) _vm.Share.Route = new Kvn.Services.Sharing.HotspotRoute(new Kvn.Services.Sharing.WindowsHotspotNetworks()); _vm.ExitRequested += () => DispatcherQueue.Post(() => { _exiting = true; _vm.Shutdown(); _tray.Dispose(); EndProcess(); });
        // the side menu (Controls/SidePane): a press opens the page, the mark follows the page that is open (ShowMenu), the title bar's first button folds it to its icons
        _vm.BeginStart(); Kvn.Ui.Anim.Off = _vm.SimpleStart;   // before the first page is made
        MenuPane.Chosen += Open; MenuBtn.Click += (_, _) => MenuPane.IsPaneOpen = !MenuPane.IsPaneOpen;
        void Badge() => MenuPane.SetBadge("updates", _vm.Updates.HasOffer || _vm.Updates.Staged);   // a dot on «Обновления» while a new version is offered or waits to be applied
        _vm.Updates.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Kvn.Core.UpdateVM.HasOffer) or nameof(Kvn.Core.UpdateVM.Staged)) DispatcherQueue.Post(Badge); }; Badge();
        SetupSearch();
        ExtendsContentIntoTitleBar = true; SetTitleBar(TitleBarGrid); AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent; AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        bool win11 = Environment.OSVersion.Version.Build >= 22000;
        if (win11) { try { SystemBackdrop = new MicaBackdrop(); Root.Background = null; } catch { } }
        ApplyTheme(Arg("--theme") is { } t ? (t == "dark" ? 2 : 1) : _vm.Cfg.ThemeIndex);
        _vm.Cfg.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Settings.ThemeIndex)) ApplyTheme(_vm.Cfg.ThemeIndex); if (e.PropertyName is nameof(Settings.AccentFollowsSystem) or nameof(Settings.AccentHex)) ApplyAccent(); };
        if (!_vm.Cfg.AccentFollowsSystem) Root.Loaded += (_, _) => ApplyAccent();
        _vm.Crumbs.CollectionChanged += (_, _) => UpdateBack();   // the back button also closes an open folder
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainVM.ChartOpen)) { ShowChart(); UpdateBack(); } if (e.PropertyName == nameof(MainVM.StateKey)) { _tray.SetState(_vm.StateKey); UpdateStatus(); } };
        // the digits of a pairing stand over every page, and the window comes forward: they have to be compared within two minutes
        PairLayer.DataContext = _vm; _vm.Devices.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(DevicesVM.Comparing)) return; bool asked = _vm.Devices.Comparing; if (asked == (PairLayer.Visibility == Visibility.Visible)) return;
            PairLayer.Visibility = asked ? Visibility.Visible : Visibility.Collapsed; if (asked && Arg("--shot") == null && !_vm.WindowActive) { AppWindow.Show(); Activate(); }
        };
        _vm.Navigate += key => DispatcherQueue.Post(() => Open(key));
        _vm.Services.PickExe = async () =>
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker(); WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this)); picker.FileTypeFilter.Add(".exe");
                return (await picker.PickSingleFileAsync())?.Path;
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException) { _vm.ShowToast("Окно выбора файла не открылось: запустите программу один раз сами, и кнопка её запомнит"); return null; }
        };
        _vm.CopyRequested += t2 => { var dp = new Windows.ApplicationModel.DataTransfer.DataPackage(); dp.SetText(t2); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp); };
        _vm.Notify += t3 => { if (_vm.Cfg.Notifications && !AppWindow.IsVisible) _tray.Balloon(t3); };
        _tray.Open += () => DispatcherQueue.Post(ToggleFromTray);   // a left click on the icon: hide a window that is shown, bring back one that is hidden or minimized (owner 2026-12-02)
        Kvn.Ui.TrayMenuWindow? trayMenu = null;
        _tray.RightClick += pt => DispatcherQueue.Post(() => { trayMenu ??= new Kvn.Ui.TrayMenuWindow(_vm, () => { AppWindow.Show(); Activate(); }, () => { _exiting = true; Close(); }); trayMenu.ShowAt(pt); });
        if (Environment.GetEnvironmentVariable("KVN_TRAY_SELFTEST") == "1")
        {   /* proof for the toggle on a real window (tools/win10_tray_toggle.ps1): the icon is really held by Explorer, and its own message (what Explorer sends for a click) goes four times to the tray window; the real visibility after each */
            _ = Task.Run(async () =>
            {
                await Task.Delay(9000); var log = Path.Combine(Environment.GetEnvironmentVariable("KVN_TRAY_SELFTEST_LOG") ?? Path.GetTempPath(), "tray-toggle.log");
                File.AppendAllText(log, $"icon held by Explorer: {_tray.IsPresent}\n");
                for (int i = 1; i <= 4; i++) { _tray.PressForTest(); await Task.Delay(1500); var tcs = new TaskCompletionSource<string>(); DispatcherQueue.Post(() => tcs.SetResult(AppWindow.IsVisible ? "visible" : "hidden")); File.AppendAllText(log, $"click {i}: {await tcs.Task}\n"); }
                var menu = new TaskCompletionSource<bool>(); _tray.RightClick += _ => menu.TrySetResult(true); _tray.PressForTest(right: true); File.AppendAllText(log, $"right button heard: {await Task.WhenAny(menu.Task, Task.Delay(3000)) == menu.Task}\n"); await Task.Delay(1000);
                DispatcherQueue.Post(() => { _exiting = true; Close(); });
            });
        }
        if (Environment.GetEnvironmentVariable("KVN_HIDE_SELFTEST") is { Length: > 0 } hideSpec)
        {   /* proof for «the window opens slowly after a long time in the background» (owner 2026-12-06, tools/win10_hide_restore.ps1): "tray:1,10,40" or "min:…" = hide (or minimise) for each number of
               minutes, bring it back the way the tray icon does, and log how long until the window thread answers and until the first frame is drawn */
            /* "+trim" ("tray+trim:2,2") empties the working set before the restore, the way Windows had trimmed the owner's app (2026-12-08: 70-130 MB resident of 250-350 MB
               private after hours in the tray, 4217 + 6483 page faults in the first two stalls); the log then says how many pages the restore faulted back */
            var parts = hideSpec.Split(':'); bool minimise = parts[0].StartsWith("min"), trim = parts[0].Contains("+trim") || parts[0].Contains("+purge"), purge = parts[0].Contains("+purge"); var minutes = parts[^1].Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var log = Path.Combine(Environment.GetEnvironmentVariable("KVN_HIDE_SELFTEST_LOG") ?? Path.GetTempPath(), "hide-restore.log");
            _ = Task.Run(async () =>
            {
                await Task.Delay(20000);
                foreach (var m in minutes)
                {
                    DispatcherQueue.Post(() => { if (minimise && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p) p.Minimize(); else AppWindow.Hide(); });
                    File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss} {(minimise ? "minimised" : "hidden")} for {m} min\n");
                    await Task.Delay(TimeSpan.FromMinutes(m));
                    string trimmed = "";
                    if (trim)
                    {
                        var me = System.Diagnostics.Process.GetCurrentProcess(); long before = me.WorkingSet64; K32EmptyWorkingSet(me.Handle);
                        if (purge) trimmed = ", " + PurgeStandby();   /* "+purge": also write the trimmed pages out and drop the standby list, so the restore reads them from disk (page file, DLLs) */
                        await Task.Delay(20000); me.Refresh(); trimmed += $", working set trimmed {before / 1048576} -> {me.WorkingSet64 / 1048576} MB (private {me.PrivateMemorySize64 / 1048576} MB)";
                    }
                    long faults0 = Kvn.Core.UiWatchdog.PageFaults();
                    var sw = System.Diagnostics.Stopwatch.StartNew(); var frame = new TaskCompletionSource<double>(); var answered = new TaskCompletionSource<double>(); double showMs = 0;
                    DispatcherQueue.Post(() =>
                    {
                        EventHandler<object>? h = null; h = (_, _) => { CompositionTarget.Rendering -= h; frame.TrySetResult(sw.Elapsed.TotalMilliseconds); }; CompositionTarget.Rendering += h;
                        ToggleFromTray(); showMs = sw.Elapsed.TotalMilliseconds;
                        DispatcherQueue.Post(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => answered.TrySetResult(sw.Elapsed.TotalMilliseconds));
                    });
                    var done = await Task.WhenAny(Task.WhenAll(frame.Task, answered.Task), Task.Delay(30000));
                    File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss} shown after {m} min: Show() returned at {showMs:0} ms, window thread free at {(answered.Task.IsCompleted ? answered.Task.Result.ToString("0") : ">30000")} ms, first frame at {(frame.Task.IsCompleted ? frame.Task.Result.ToString("0") : ">30000")} ms, page faults {Kvn.Core.UiWatchdog.PageFaults() - faults0}{trimmed}\n");
                    await Task.Delay(15000);
                }
                File.AppendAllText(log, "HIDEDONE\n"); DispatcherQueue.Post(() => { _exiting = true; Close(); });
            });
        }
        if (int.TryParse(Environment.GetEnvironmentVariable("KVN_RECONNECT_SELFTEST"), out var reconnects) && reconnects > 0)
        {   /* proof for what the window does around a connect (tools/win10_connect_trace.ps1): after the start's auto-connect, the power button's own command off and on again, N times */
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < reconnects; i++) { await Task.Delay(12000); DispatcherQueue.Post(() => _vm.ConnectCmd.Execute(null)); await Task.Delay(4000); DispatcherQueue.Post(() => _vm.ConnectCmd.Execute(null)); }
            });
        }
        AppWindow.Closing += (_, e) => { if (_vm.Cfg.CloseToTray && !_exiting && Arg("--shot") == null) { e.Cancel = true; AppWindow.Hide(); } };
        Closed += (_, _) => { _vm.Shutdown(); _tray.Dispose(); if (Arg("--shot") == null) EndProcess(); };
        SetupToasts(); 
        if (Environment.GetEnvironmentVariable("KVN_TEST_FAULT") is { Length: > 0 } fault)   // a test hook: a real error in a handler of the window («window», «flood») or a real end inside native code («native»), to see what the program does with it
        {
            async void Late() { await Task.Delay(50); throw new InvalidOperationException("KVN_TEST_FAULT async"); }
            int n = 0; _testFault = DispatcherQueue.Timer(TimeSpan.FromSeconds(fault == "flood" ? 0.2 : 4), true, t =>
            {
                n++; if (fault == "native") Environment.FailFast("KVN_TEST_FAULT"); if (fault == "window" && n >= 3) t.Stop();
                if (fault == "window" && n == 2) { Late(); return; }                                                                    // the rest of an async void handler
                if (fault == "window" && n == 3) { DispatcherQueue.Post(() => throw new InvalidOperationException("KVN_TEST_FAULT post")); return; }   // an item of the queue
                throw new InvalidOperationException("KVN_TEST_FAULT timer");
            }); _testFault.Start();
        }
        if (Environment.GetEnvironmentVariable("KVN_START_PAGE") is { Length: > 0 } startPage) DispatcherQueue.Post(() => Open(startPage));   // a developer/test hook: open this page ("routing/config") at start
        _tour = new TourLayer(Root, _vm.Tour, path => { if (path != null) Open(path); return Task.CompletedTask; }, LocateTarget);
        InitWindowMemory(Arg("--shot") == null); Go("dashboard"); if (Arg("--shot") == null || Environment.GetEnvironmentVariable("KVN_SHOT_PAGES_WARM") == "1") Root.Loaded += async (_, _) => { await Task.Delay(2500); if (!_vm.SimpleStart) WarmPages(); }; 
        if (Arg("--shot") is { } dir) Root.Loaded += async (_, _) => { try { await ShootAll(dir); } catch (Exception ex) { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash.txt"), ex.ToString()); Environment.Exit(2); } };
        else { if (Spike.App.StartLink is { } startLink) Root.Loaded += async (_, _) => { await Task.Delay(1200); OpenLink(startLink); }; else if (_vm.Cfg.StartMinimized || _args.Contains("--tray")) DispatcherQueue.Post(() => AppWindow.Hide()); else if (!_vm.Cfg.TourDone) Root.Loaded += async (_, _) => { await Task.Delay(1500); if (!_vm.Cfg.TourDone && !_vm.Tour.Active) _vm.Tour.Start(); }; if (_vm.Cfg.AutoConnect || _args.Contains("--reconnect")) DispatcherQueue.Post(() => _vm.ConnectCmd.Execute(null)); }   // --reconnect: a silent update restarted the app while the VPN was on
    }

    /// Everything that matters is already done (cores stopped, system proxy restored, data saved, tray icon removed). The framework's own teardown then dies in
    /// CoreMessagingXP.dll (stowed exception 0xC000027B, seen on Windows 10 with Windows App SDK 2.7), which can raise the "stopped working" dialog on exit. Ending the
    /// process ourselves, after the cleanup, avoids that.
    /// False: the program has to end (App.OnWindowError).
    internal bool NoteError(Exception e) => _vm?.NoteWindowError(e) ?? false;
    static void EndProcess() { try { System.Diagnostics.Process.GetCurrentProcess().Kill(); } catch (InvalidOperationException) { } }

    TourLayer? _tour;

    /// Where on the window the target of a tour step is: an item of the side menu (`nav:key`), a named element of the open page (`el:Name`) or the whole page (null). Null = not found (the tour then lights nothing).
    /// The pages keep their scroll position, so a target out of view is scrolled to first (asked for once: a target taller than the window never fits) and measured at the next attempt of the tour.
    string? _sought; Microsoft.UI.Dispatching.DispatcherQueueTimer? _testFault;
    Rect? LocateTarget(string? spec)
    {
        FrameworkElement? element = spec switch
        {
            null => Host,
            _ when spec.StartsWith("nav:") => MenuPane.Row(spec[4..]),
            _ when spec.StartsWith("el:") => FindByName(Host.Content as DependencyObject, spec[3..]),
            _ => null,
        };
        if (element is null || element.ActualWidth < 2) return null;
        try { var box = element.TransformToVisual(Root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            double top = Host.TransformToVisual(Root).TransformPoint(new Point(0, 0)).Y; bool hidden = spec is not null && spec.StartsWith("el:") && (box.Y < top - 2 || box.Bottom > Root.ActualHeight + 2);
            if (hidden && _sought != spec) { _sought = spec; element.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false }); return null; }
            if (!hidden) _sought = null;
            return box; } catch (ArgumentException) { return null; }
    }

    static FrameworkElement? FindByName(DependencyObject? parent, string name)
    {
        if (parent is null) return null;
        if (parent is FrameworkElement fe && fe.Name == name) return fe;
        int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++) { var found = FindByName(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i), name); if (found is not null) return found; }
        return null;
    }

    /// A section of the menu: a leaf page from the shared PageCache, or the tab host of a section with tabs (kept in the tree; its tabs come from PageCache too).
    FrameworkElement Section(string key)
    {
        if (_pages.TryGetValue(key, out var made)) return made;
        var item = Kvn.Ui.Nav.Items.First(i => i.Key == key); FrameworkElement p;
        if (item.Tabs == null) p = Kvn.Ui.Controls.PageCache.Get(key, _vm);
        else { p = new Kvn.Ui.Controls.TabHost(item) { DataContext = _vm }; ((IPage)p).Attach(_vm); Kvn.Ui.Controls.SlideHost.Keep(p); }
        _pages[key] = p; return p;
    }

    /// After the start, while the window is idle: every section and tab nobody opened yet is built and laid out ahead (PageCache.WarmUp), so the first open is as fast as a return.
    void WarmPages()
    {
        var keys = new List<string>(); foreach (var it in Kvn.Ui.Nav.Items) { if (it.Tabs is null) keys.Add(it.Key); else foreach (var t in it.Tabs) keys.Add(t.Key); }
        Kvn.Ui.Controls.SlideHost? HostOf(string leaf)
        {
            var it = Kvn.Ui.Nav.Items.FirstOrDefault(i => i.Key == leaf && i.Tabs is null); if (it is not null) return Host;
            var section = Kvn.Ui.Nav.Items.FirstOrDefault(i => i.Tabs?.Any(t => t.Key == leaf) == true); if (section is null) return null;
            bool fresh = !_pages.ContainsKey(section.Key); var th = (Kvn.Ui.Controls.TabHost)Section(section.Key); if (fresh) { th.Select(section.Tabs![0].Key); Host.Prepare(th); }
            return th.WarmHost(leaf);
        }
        Kvn.Ui.Controls.PageCache.WarmUp(DispatcherQueue, _vm, keys, HostOf);
    }

    /// What the service says about its lines, in the list and on the complaint page (owner 2026-12-25). Pictures only: the marks are put by hand here.
    async Task ShootLines(string dir, string theme)
    {
        _vm.PreviewLines(old: true); await Task.Delay(500); await Save(Path.Combine(dir, $"{theme}-servers-service-marks-old.png"));   // the service is out of reach for three hours
        _vm.PreviewLines(); await Task.Delay(500); await Save(Path.Combine(dir, $"{theme}-servers-service-marks.png"));
        if (_vm.Rows.Select(r => r.Server).OfType<ServerItem>().Skip(4).FirstOrDefault() is not { } line) return;
        foreach (var (name, answer, resources) in new (string, Kvn.Services.Reports.ComplaintState?, bool)[] { ("complaint", null, false), ("complaint-other", null, true), ("complaint-accepted", Kvn.Services.Reports.ComplaintState.Accepted, false), ("complaint-waiting", Kvn.Services.Reports.ComplaintState.Waiting, false) })
        { _ = _vm.PreviewComplaint(line, answer, resources); await Task.Delay(1200); await Save(Path.Combine(dir, $"{theme}-{name}.png")); CloseFullPage(); await Task.Delay(400); }
    }

    /// Every page open of this run (key, first time, build ms, first frame ms): the timing run (KVN_SHOT_PAGES) reads it.
    public static readonly List<(string Key, bool First, double BuildMs, double TotalMs)> PageTimings = new();
    void Go(string key, string? tab = null)
    {
        int before = Array.FindIndex(Kvn.Ui.Nav.Items.ToArray(), i => i.Key == _key); if (_key.Length > 0 && key != _key && !_goingBack) _back.Push(_key); _key = key; UpdateBack(); _vm.Programs.SetPageShown(key == "programs"); _vm.Programs.SetDashboardShown(key == "dashboard"); _vm.SetServersShown(key == "servers"); _vm.Devices.SetActive(key == "devices"); _vm.Share.SetActive(key == "devices");
        var item = Kvn.Ui.Nav.Items.First(i => i.Key == key); int after = Array.FindIndex(Kvn.Ui.Nav.Items.ToArray(), i => i.Key == key);
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); bool first = !_pages.ContainsKey(key); double buildMs = 0;
        if (!_pages.TryGetValue(key, out var p))
        {
            p = Section(key);
            if (item.Tabs != null && tab == null) ((Kvn.Ui.Controls.TabHost)p).Select(item.Tabs[0].Key);
        }
        if (first) buildMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (tab != null && p is Kvn.Ui.Controls.TabHost th) th.Select(tab);
        ShowMenu(); Host.SlideTo(p, before < 0 ? 0 : Math.Sign(after - before));
        // how long a page takes to open (owner 2026-12-21: «открывается так будто питон»): built (only the first time) and first frame drawn after the click
        var shownKey = tab is null ? key : key + "/" + tab; EventHandler<object>? onFrame = null;
        onFrame = (_, _) => { CompositionTarget.Rendering -= onFrame; var total = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds; PageTimings.Add((shownKey, first, buildMs, total)); Kvn.Domain.Tracing.Write(total >= 100 ? "WARN" : "INFO", "окно", $"страница «{shownKey}»: {(first ? $"построена за {buildMs:0} мс, " : "")}первый кадр через {total:0} мс{(first ? " (первое открытие)" : "")}"); };
        CompositionTarget.Rendering += onFrame;   // later item: the page comes from the right; earlier: from the left
    }
    /// Jump to "group" or "group/tab" (from the global search, other pages, the tray).
    string? CurrentTab(string key) => _pages.TryGetValue(key, out var p) && p is Kvn.Ui.Controls.TabHost { CurrentTab: { Length: > 0 } tab } ? tab : null;
    void ShowMenu() { if (_key.Length > 0) MenuPane.Mark(Kvn.Core.SideMenu.Marked(_key, CurrentTab(_key))); }
    void Open(string path)
    {
        var parts = path.Split('/'); var it = Kvn.Ui.Nav.Items.FirstOrDefault(i => i.Key == parts[0]); if (it == null) return;
        Go(it.Key, parts.Length > 1 ? parts[1] : null);
    }

    // ---- global search in the title bar (Ctrl+K): pages, tabs, servers; quick-jump list when empty ----
    List<SearchHit> Pages(string q)
    {
        var l = new List<SearchHit>();
        foreach (var it in Kvn.Ui.Nav.Items)
        {
            if (it.Tabs == null) { if (q.Length == 0 || it.Title.Contains(q, StringComparison.OrdinalIgnoreCase)) l.Add(new SearchHit { Title = it.Title, Sub = "Страница", Glyph = it.Glyph, Right = "Перейти", Run = () => Open(it.Key) }); continue; }
            foreach (var t in it.Tabs) if (q.Length == 0 || t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || it.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
                l.Add(new SearchHit { Title = t.Title, Sub = "Страница · " + it.Title, Glyph = it.Glyph, Right = "Перейти", Run = () => Open(it.Key + "/" + t.Key) });
        }
        return l;
    }
    List<SearchHit> Hits(string q)
    {
        var hits = Pages(q); if (q.Length == 0) hits = hits.Take(8).ToList();
        if (q.Length > 0) foreach (var s in _vm.All.Where(x => x.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || x.Group.Contains(q, StringComparison.OrdinalIgnoreCase) || x.Address.Contains(q) || x.Proto.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(8).ToList())
            { var srv = s; hits.Add(new SearchHit { Title = srv.Name, Sub = $"Сервер · {srv.Proto} · {srv.Group}", Glyph = "\uE774", FlagCode = srv.Country, Right = srv.PingText, Run = () => { _vm.FocusServer(srv); Open("servers/list"); } }); }
        if (hits.Count == 0) hits.Add(new SearchHit { Title = "Ничего не найдено", Sub = "Попробуйте имя сервера, страницы или протокола", Glyph = "\uE721" });
        return hits;
    }
    void ShowHits(string q) { SearchBox.ItemsSource = Hits(q); SearchBox.IsSuggestionListOpen = true; }
    void SetupSearch()
    {
        SearchBox.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => { if (SearchBox.Text.Length == 0) ShowHits(""); }), true);   // quick-jump list only on click, never on its own
        SearchBox.TabIndex = 50;   // keep first focus off the search box at startup
        SearchBox.TextChanged += (s, e) => { if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowHits(s.Text.Trim()); };
        SearchBox.SuggestionChosen += (s, e) => { if (e.SelectedItem is SearchHit h && h.Run != null) { h.Run(); s.Text = ""; s.IsSuggestionListOpen = false; } };
        SearchBox.QuerySubmitted += (s, e) => { var h = e.ChosenSuggestion as SearchHit ?? (s.ItemsSource as List<SearchHit>)?.FirstOrDefault(x => x.Run != null); if (h?.Run != null) { h.Run(); s.Text = ""; s.IsSuggestionListOpen = false; } };
        // Ctrl+V anywhere outside a text box: a pasted subscription, key or link of any protocol opens the add window at once (in a text box the paste is the text box's own: it handles the key before this handler sees it)
        Root.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler(async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.V || !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            if (_vm.Tour.Active || Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Count > 0) return;
            var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot); if (focused is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or ComboBox or NumberBox) return;
            try { var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent(); if (!content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return; await _vm.PasteAsync(await content.GetTextAsync()); }
            catch (Exception) { /* the clipboard is busy or holds something else: nothing to add */ }
        }), false);
        // F11: the whole screen and back (the window itself, with the title bar hidden, the way a browser does it)
        if (Environment.GetEnvironmentVariable("KVN_UI_TRACE") == "1")   // test aid: where does a mouse press land? (never on in a normal run)
            Root.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
            {
                var pt = e.GetCurrentPoint(Root).Position; var hits = Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(pt, Root).Take(3).Select(x => (x as FrameworkElement)?.Name is { Length: > 0 } n ? n : x.GetType().Name);
                _vm.Log("INFO", "ui", $"нажатие мыши {pt.X:0},{pt.Y:0}: {string.Join(" > ", hits)}");
            }), true);
        TitleLogo.Tapped += (_, _) => Anim.Spin(TitleLogo);
        // the version in the title bar: opens «Обновления» and starts the check at once
        VersionChip.Tapped += (_, e) => { e.Handled = true; Open("updates"); if (_vm.Updates.CheckCmd.CanExecute(null)) _vm.Updates.CheckCmd.Execute(null); };
        foreach (FrameworkElement el in new FrameworkElement[] { TitleBarGrid, TitleLogo, MenuBtn, BackBtn, StatusBtn, SearchBox, VersionChip }) el.SizeChanged += (_, _) => UpdateTitleBarPassthrough();
        BackBtn.Click += (_, _) => GoBack(); StatusBtn.Click += (_, _) => { _vm.Log("INFO", "ui", "Нажатие на статус в заголовке: " + (_vm.StateKey == "off" ? "подключение" : "отключение")); if (_vm.ConnectCmd.CanExecute(null)) _vm.ConnectCmd.Execute(null); };
        // the shortcut hints of the accelerators of the window (they showed «Alt+Left» in a pop-up over whatever the pointer rested on) are off: the controls carry normal Russian tooltips instead
        Root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden; Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(BackBtn, "Назад (Alt + ←)");
        var backKey = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Left, Modifiers = Windows.System.VirtualKeyModifiers.Menu }; backKey.Invoked += (_, e) => { e.Handled = true; GoBack(); }; Root.KeyboardAccelerators.Add(backKey);
        var esc = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };   // Esc closes the open folder of the server list (not while a text box or a popup has the key)
        esc.Invoked += (_, e) =>
        {
            // A hover tip is a popup too, but it never owns the key: only a real popup (a menu, a flyout, a drop-down list) does
            var open = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Where(p => p.Child is not Microsoft.UI.Xaml.Controls.ToolTip).ToList();
            var focus = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot);
            _vm.Log("INFO", "ui", $"Esc: page={_page != null} chart={_vm.ChartOpen} key={_key} popups={string.Join(",", open.Select(p => p.Child?.GetType().Name))} focus={focus?.GetType().Name} inFolder={_vm.InFolder}");
            if (_page != null || _vm.ChartOpen || _key != "servers" || open.Count > 0 || focus is TextBox or PasswordBox or AutoSuggestBox) return;
            if (_vm.GoUp()) e.Handled = true;
        }; Root.KeyboardAccelerators.Add(esc);
        var full = new KeyboardAccelerator { Key = Windows.System.VirtualKey.F11 }; full.Invoked += (_, e) => { e.Handled = true; ToggleFullScreen(); }; Root.KeyboardAccelerators.Add(full);
        var k = new KeyboardAccelerator { Key = Windows.System.VirtualKey.K, Modifiers = Windows.System.VirtualKeyModifiers.Control }; k.Invoked += (_, e) => { SearchBox.Focus(FocusState.Keyboard); if (SearchBox.Text.Length == 0) ShowHits(""); e.Handled = true; }; Root.KeyboardAccelerators.Add(k);
        // the other shortcuts of the whole window (the table is `Hotkeys`; the list's own keys are in the server page)
        var journal = new KeyboardAccelerator { Key = Windows.System.VirtualKey.L, Modifiers = Windows.System.VirtualKeyModifiers.Control }; journal.Invoked += (_, e) => { Open("logs"); e.Handled = true; }; Root.KeyboardAccelerators.Add(journal);
        var addServer = new KeyboardAccelerator { Key = Windows.System.VirtualKey.N, Modifiers = Windows.System.VirtualKeyModifiers.Control }; addServer.Invoked += (_, e) => { _vm.AddServerCmd.Execute(null); e.Handled = true; }; Root.KeyboardAccelerators.Add(addServer);
    }
    /// A custom title bar drags the window wherever the app has not said "clicks here are the app's": the back button, the status chip and the search box are declared as passthrough rectangles (in window pixels), so a mouse click reaches them.
    void UpdateTitleBarPassthrough()
    {
        try
        {
            if (Root.XamlRoot is not { } xr) return; double scale = xr.RasterizationScale; var rects = new List<Windows.Graphics.RectInt32>();
            foreach (FrameworkElement el in new FrameworkElement[] { TitleLogo, MenuBtn, BackBtn, StatusBtn, SearchBox, VersionChip })
            {
                if (el.ActualWidth <= 0) continue; var b = el.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, el.ActualWidth, el.ActualHeight));
                rects.Add(new Windows.Graphics.RectInt32((int)(b.X * scale), (int)(b.Y * scale), (int)Math.Ceiling(b.Width * scale), (int)Math.Ceiling(b.Height * scale)));
            }
            Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, rects.ToArray());
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { /* the window is not ready yet: the next size change sets it */ }
    }
    /// The title-bar back button: closes the full-screen traffic chart first, else returns to the page the person came from.
    void GoBack()
    {
        if (_page != null) { _page.Close(false); return; }
        if (_vm.ChartOpen) { _vm.CloseChartCmd.Execute(null); return; }
        if (_key == "servers" && _vm.GoUp()) return;   // an open folder of the server list closes first
        if (_back.Count == 0) return;
        _goingBack = true; try { Open(_back.Pop()); } finally { _goingBack = false; UpdateBack(); }
    }
    void UpdateBack() => BackBtn.IsEnabled = _page != null || _vm.ChartOpen || _back.Count > 0 || (_key == "servers" && _vm.InFolder);
    void ToggleFullScreen()
    {
        var presenter = AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen ? Microsoft.UI.Windowing.AppWindowPresenterKind.Default : Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen;
        AppWindow.SetPresenter(presenter);
    }
    /// The accent colour: the Windows one (the overrides are removed) or the chosen one (the seven accent resources are replaced). The Fluent brushes are resolved when a theme is applied, so the window's theme is switched there and back to make every control take the new colour.
    void ApplyAccent()
    {
        var r = Application.Current.Resources; var shades = Kvn.Ui.AccentColors.Shades(Kvn.Ui.AccentColors.Parse(_vm.Cfg.AccentHex));
        foreach (var kv in shades) { if (_vm.Cfg.AccentFollowsSystem) r.Remove(kv.Key); else r[kv.Key] = kv.Value; }
        var theme = Root.RequestedTheme; Root.RequestedTheme = theme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark; Root.RequestedTheme = theme;
    }
    // status chip in the title bar (like the "Работает" chip in Zapret GUI)
    SolidColorBrush? _dotBrush, _chipBrush; string _chipState = "";
    /// The status line of the title bar: the colour of the state (grey off, amber connecting, green on), a dot that pulses while it works, a short pop when the state changes. A click on it starts or stops the VPN.
    void UpdateStatus()
    {
        var silent = _vm.StateKey == "silent"; var on = silent || _vm.StateKey == "on"; var busy = _vm.IsBusy; var c = silent ? Windows.UI.Color.FromArgb(255, 229, 72, 77) : on ? Windows.UI.Color.FromArgb(255, 46, 194, 126) : busy ? Windows.UI.Color.FromArgb(255, 245, 166, 35) : Windows.UI.Color.FromArgb(255, 142, 142, 147);
        StatusText.Text = _vm.StateText; ToolTipService.SetToolTip(StatusBtn, on || busy ? "Нажмите, чтобы отключиться" : "Нажмите, чтобы подключиться");
        if (_dotBrush == null)
        {
            _dotBrush = new SolidColorBrush(c); _chipBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(40, c.R, c.G, c.B));
            StatusDot.Fill = _dotBrush; StatusChip.Background = _chipBrush; StatusChip.RenderTransform = new ScaleTransform();
        }
        else { Anim.ColorToArgb(_dotBrush, 255, c.R, c.G, c.B); Anim.ColorToArgb(_chipBrush, 40, c.R, c.G, c.B); }
        var key = silent ? "silent" : on ? "on" : busy ? "busy" : "off";
        if (key == _chipState) return;
        bool first = _chipState.Length == 0; _chipState = key;
        if (key != "busy") Anim.Stop(StatusDot, "Opacity", 1); else Anim.Run(StatusDot, "Opacity", 1, 0.3, 600, loop: true, reverse: true);   // only a connection in progress pulses: an endless animation keeps the window drawing at the screen's refresh rate for as long as the VPN is up
        if (!first && StatusChip.RenderTransform is ScaleTransform st) { Anim.Run(st, "ScaleX", 1, 1.1, 170, reverse: true); Anim.Run(st, "ScaleY", 1, 1.1, 170, reverse: true); }
    }

    void ApplyTheme(int i)
    {
        Root.RequestedTheme = i switch { 1 => ElementTheme.Light, 2 => ElementTheme.Dark, _ => ElementTheme.Default };
        bool dark = i == 2 || (i == 0 && Application.Current.RequestedTheme == ApplicationTheme.Dark); var fg = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        AppWindow.TitleBar.ButtonForegroundColor = fg; AppWindow.TitleBar.ButtonHoverForegroundColor = fg; UpdateStatus();
    }
    // ---- full-screen pages in place of dialogs ----
    Kvn.Ui.Controls.FullPage? _page;
    /// «Раздел › Вкладка» of the page that is open now: the front of every breadcrumb.
    List<string> RootCrumbs()
    {
        var crumbs = new List<string>(); var item = Kvn.Ui.Nav.Items.FirstOrDefault(i => i.Key == _key); if (item == null) return crumbs; crumbs.Add(item.Title);
        if (item.Tabs is { Length: > 1 } && _pages.TryGetValue(_key, out var p) && p is Kvn.Ui.Controls.TabHost th && item.Tabs.FirstOrDefault(t => t.Key == th.CurrentTab) is { } tab) crumbs.Add(tab.Title);
        return crumbs;
    }
    /// Shows `body` as a page over the whole window under the title bar and waits until it is closed; true when the main action was taken.
    async Task<bool> ShowPage(string title, FrameworkElement body, string? primary, string close, Func<bool>? onPrimary = null, Action<Action>? bindClose = null)
    {
        _page?.Close(false);
        var crumbs = RootCrumbs(); crumbs.Add(title);
        var page = new Kvn.Ui.Controls.FullPage(crumbs, body, primary, close, onPrimary); _page = page; bindClose?.Invoke(() => page.Close(false));
        PageLayer.Children.Clear(); PageLayer.Children.Add(page); PageLayer.Visibility = Visibility.Visible; UpdateBack(); Anim.SlideIn(page, 0, 24, 240);
        var ok = await page.Done;
        if (ReferenceEquals(_page, page)) { _page = null; PageLayer.Visibility = Visibility.Collapsed; PageLayer.Children.Clear(); UpdateBack(); }
        return ok;
    }
    /// Screenshot runs: close the page that is open.
    void CloseFullPage() => _page?.Close(false);

    Kvn.Ui.Pages.ChartOverlay? _overlay;
    void ShowChart()
    {
        if (_vm.ChartOpen)
        {
            if (_overlay == null) { _overlay = new Kvn.Ui.Pages.ChartOverlay { DataContext = _vm }; _overlay.Attach(_vm); _overlay.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { _vm.CloseChartCmd.Execute(null); e.Handled = true; } }; Overlay.Content = _overlay; }
            Overlay.Visibility = Visibility.Visible; Anim.SlideIn(_overlay, 0, 18, 260); _overlay.Focus(FocusState.Programmatic);
        }
        else { Overlay.Visibility = Visibility.Collapsed; }
    }
    /// The notifications are drawn by the list in the XAML; the mouse over one stops its count, and a window nobody looks at keeps them.
    void SetupToasts()
    {
        ToastStack.DataContext = _vm;
        ToastItem? OwnerOf(object? source) { for (var d = source as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d)) if (d is FrameworkElement { DataContext: ToastItem item }) return item; return null; }
        ToastStack.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((s, e) => OwnerOf(e.OriginalSource)?.PointerEntered()), true);
        ToastStack.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((s, e) => OwnerOf(e.OriginalSource)?.PointerLeft()), true);
        // a click on a notification closes it (they used to pile up over the buttons under them); a click on its own button does the button's job and is not a dismissal
        ToastStack.Tapped += (s, e) => { var item = OwnerOf(e.OriginalSource); if (item is not null && e.OriginalSource is not Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) item.Dismiss(); };
        Activated += (_, e) => _vm.WindowActive = e.WindowActivationState != WindowActivationState.Deactivated;
        StartPerfLog(); Kvn.Domain.Tracing.Ready("окно построено");
        if (_vm.Persist) _ = Task.Run(() =>
        {   // another copy of the program already running (an old one that did not close, a second start): named in the journal so a «two copies» problem is visible at once
            try
            {
                var others = System.Diagnostics.Process.GetProcessesByName("ZapretKVN").Where(x => x.Id != Environment.ProcessId).Select(x => { try { return $"№{x.Id} с {x.StartTime:HH:mm:ss}, {x.WorkingSet64 / 1048576} МБ"; } catch (Exception) { return $"№{x.Id}"; } }).ToList();
                if (others.Count > 0) _vm.Log("WARN", "app", "Рядом уже работает другая копия программы: " + string.Join("; ", others));
            }
            catch (Exception) { }
        });
        Activated += FirstActivated;
    }
    bool _firstActivated; void FirstActivated(object s, Microsoft.UI.Xaml.WindowActivatedEventArgs e) { if (_firstActivated) return; _firstActivated = true; Kvn.Domain.Tracing.Ready("окно показано и получило фокус"); }

    // One line a minute in the journal: how much CPU the app itself used, in what state the window and the connection were, and which graphics adapter the picture runs on. It lets a person (or a report) say what the
    // app costs on THEIR machine without any tool: the same numbers as Task Manager, taken over a minute (the first measurement of 2026-11-29 showed 27 % of a core on a machine without a GPU).
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _perfTimer; TimeSpan _perfCpu; long _perfAt, _perfFrames; uint _uiThread; Dictionary<int, double> _perfThreads = new(); Kvn.Core.UiWatchdog? _watchdog; long _perfSceneFrames; (int, int, int, TimeSpan) _perfGc; long _perfRaised; Dictionary<int, TimeSpan> _perfKids = new();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool K32EmptyWorkingSet(IntPtr process);   // the hide/restore self-test's "+trim"
    /// The self-test's "+purge" (needs an elevated run): flush the modified list to the page file, then empty the standby list, as RAMMap's "Empty standby list" does.
    static string PurgeStandby()
    {
        if (!OpenProcessToken(System.Diagnostics.Process.GetCurrentProcess().Handle, 0x28, out var token)) return "purge: no token";
        var tp = new TokenPrivileges { Count = 1, Attributes = 2 }; if (!LookupPrivilegeValueW(null, "SeProfileSingleProcessPrivilege", out tp.Luid)) return "purge: no privilege";
        AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero); int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        int flush = 3, standby = 4; uint a = NtSetSystemInformation(80, ref flush, 4), b = NtSetSystemInformation(80, ref standby, 4);
        return $"purge: privilege {err}, flush modified 0x{a:x}, empty standby 0x{b:x}";
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 4)] struct TokenPrivileges { public uint Count; public long Luid; public uint Attributes; }
    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);
    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, uint len, IntPtr prev, IntPtr retLen);
    [System.Runtime.InteropServices.DllImport("ntdll.dll")] static extern uint NtSetSystemInformation(int infoClass, ref int info, int length);
    void StartPerfLog()
    {
        if (!_vm.Persist) return; _uiThread = GetCurrentThreadId();
        using (var p0 = System.Diagnostics.Process.GetCurrentProcess()) _perfCpu = p0.TotalProcessorTime; _perfAt = System.Diagnostics.Stopwatch.GetTimestamp();
        _vm.Log("INFO", "perf", "отрисовка: " + GpuInfo.Summary);
        _watchdog = new Kvn.Core.UiWatchdog(a => DispatcherQueue.Post(() => a()), Environment.CurrentManagedThreadId, GetCurrentThreadId()); _perfGc = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration());
                // The summary is gathered off the window thread: reading the threads and the other processes of the machine took about 0.3 s, and the watchdog caught it as a freeze of the window once a minute. Only what belongs to the window is read here.
        _perfTimer = DispatcherQueue.Timer(TimeSpan.FromMinutes(1), true, tick =>
        {
            string state = AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } ? "свёрнуто" : AppWindow.IsVisible ? (_vm.WindowActive ? "открыто, в фокусе" : "открыто, не в фокусе") : "скрыто в трей";
            string stateKey = _vm.StateKey, pageKey = _key; long drawnNow = Kvn.Ui.Controls.ConnectionScene.FramesDrawn; string loops = Anim.RunningLoops;
            _ = Task.Run(() =>
            {
            try
            {
                using var p = System.Diagnostics.Process.GetCurrentProcess(); var cpu = p.TotalProcessorTime; long now = System.Diagnostics.Stopwatch.GetTimestamp(); double wall = (now - _perfAt) / (double)System.Diagnostics.Stopwatch.Frequency;
                double pct = wall > 1 ? (cpu - _perfCpu).TotalSeconds / wall * 100 : 0; _perfCpu = cpu; _perfAt = now;

                // who spends it: the interface thread, the busiest other thread (by its system id and priority: 15 is the compositor that draws the window, 8-10 the thread pool) and the rest — a CPU number alone cannot say where it goes (2026-12-21: a thread at 100 % for 32 min on the owner's PC could not be told apart afterwards)
                double uiPct = 0, topPct = 0, restPct = 0; int topId = 0, topPrio = 0; var now2 = new Dictionary<int, double>();
                foreach (System.Diagnostics.ProcessThread t in p.Threads) { double sec; try { sec = t.TotalProcessorTime.TotalSeconds; } catch (Exception) { continue; } now2[t.Id] = sec; double d = (sec - (_perfThreads.TryGetValue(t.Id, out var before) ? before : 0)) / Math.Max(1, wall) * 100; if (t.Id == _uiThread) uiPct = d; else if (d > topPct) { restPct += topPct; topPct = d; topId = t.Id; try { topPrio = t.CurrentPriority; } catch (Exception) { topPrio = 0; } } else restPct += d; }
                _perfThreads = now2;
                // where the rest goes: the garbage collector, memory, how the window answered (the watchdog), and — in the detailed journal — what each core process used
                var gc = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration()); var w = _watchdog?.Take() ?? default;
                Kvn.Domain.Tracing.Write("INFO", "perf", $"работа: сборки мусора {gc.Item1 - _perfGc.Item1}/{gc.Item2 - _perfGc.Item2}/{gc.Item3 - _perfGc.Item3} (пауза {(gc.Item4 - _perfGc.Item4).TotalMilliseconds:0} мс); память {p.WorkingSet64 / 1048576} МБ (частная {p.PrivateMemorySize64 / 1048576} МБ); потоков {p.Threads.Count}, дескрипторов {p.HandleCount}; окно отвечало: самый долгий ответ {w.MaxLatencyMs:0} мс, зависаний {w.Stalls}" + (w.Stalls > 0 ? $" (худшее {w.WorstStallMs:0} мс)" : ""));
                _perfGc = gc;
                { p.Refresh(); int privMb = (int)(p.PrivateMemorySize64 / 1048576); DispatcherQueue.Post(() => _vm.NoteMemory(privMb)); }   // the automatic memory trigger of the diagnostics (far over normal: one cleaned summary a day)
                // Where the private bytes are (owner 2026-12-05: «memory leak»): the .NET heap against the rest of the process. A leak of managed objects shows as «after the last full collection» growing; a leak outside the heap shows as «вне кучи» growing while that stays flat. Read from the collector's own record, so nothing is forced.
                {
                    const double Mb = 1048576.0; var info = GC.GetGCMemoryInfo(); var full = GC.GetGCMemoryInfo(GCKind.FullBlocking); double Gen(GCMemoryInfo i, int g) => i.GenerationInfo.Length > g ? i.GenerationInfo[g].SizeAfterBytes / Mb : 0; double committed = info.TotalCommittedBytes / Mb;
                    Kvn.Domain.Tracing.Write("INFO", "perf", $"куча .NET: занято {GC.GetTotalMemory(false) / Mb:0} МБ, зафиксировано {committed:0} МБ, фрагментация {info.FragmentedBytes / Mb:0} МБ; после последней полной сборки (№{full.Index}): поколения {Gen(full, 0):0}/{Gen(full, 1):0}/{Gen(full, 2):0} МБ, большие объекты {Gen(full, 3):0} МБ, закреплённые {Gen(full, 4):0} МБ, выжило {full.PromotedBytes / Mb:0} МБ; вне кучи около {p.PrivateMemorySize64 / Mb - committed:0} МБ; уведомлений окну {Kvn.Core.Obs.RaisedTotal - _perfRaised} за минуту, слушателей у главной модели {_vm.Listeners}"); _perfRaised = Kvn.Core.Obs.RaisedTotal;
                }
                if (Kvn.Domain.Tracing.Detailed)
                {
                    var kids = new List<string>(); var seen = new Dictionary<int, TimeSpan>();
                    foreach (var name in new[] { "sing-box", "xray", "hysteria", "naive", "zapret-amnezia", "winws2" })
                        foreach (var kp in System.Diagnostics.Process.GetProcessesByName(name)) using (kp) { try { var t = kp.TotalProcessorTime; seen[kp.Id] = t; double d = _perfKids.TryGetValue(kp.Id, out var before) ? (t - before).TotalSeconds / Math.Max(1, wall) * 100 : 0; kids.Add($"{name} {d:0.#} %"); } catch (Exception) { } }
                    _perfKids = seen; if (kids.Count > 0) Kvn.Domain.Tracing.Write("INFO", "perf", "ядра (доля одного ядра за минуту): " + string.Join(", ", kids));
                }
                if (Kvn.Services.ProcessTrafficMonitor.TakeSummary() is { } polls) Kvn.Domain.Tracing.Write("INFO", "perf", polls);
                if (Kvn.Ui.Controls.ConnectionScene.TakeFrameSummary(_perfSceneFrames, out var framesNow) is { } sceneLine) Kvn.Domain.Tracing.Write("INFO", "perf", sceneLine); _perfSceneFrames = framesNow;
                Kvn.Domain.Tracing.Write("INFO", "perf", $"потоки: интерфейс {uiPct:0.#} %, самый занятый другой {topPct:0.#} % (№{topId}, приоритет {topPrio}), остальные {restPct:0.#} %"); _vm.NoteBusiestThread(Math.Max(uiPct, topPct), uiPct >= topPct ? (int)_uiThread : topId, topPrio, pageKey);
                Kvn.Domain.Tracing.Write("INFO", "perf", $"процессор: приложение {pct:0.#} % одного ядра за минуту; окно: {state}; соединение: {stateKey}; страница: {pageKey}; кадров анимации подключения за минуту: {drawnNow - _perfFrames}; бесконечных анимаций: {(loops.Length > 0 ? loops : "нет")}"); _perfFrames = drawnNow;
            }
            catch (Exception) { }
            });
        });
        _perfTimer.Start();
    }

    /// Everything the view model posts to the window runs here: an exception in one callback is written to the journal and to the app-error queue and the window carries on,
    /// instead of escaping into the message loop (that ends the whole app with a stowed exception and no trace).
    /// Another start of the program found this copy running: show the window (also from the tray or when minimised) instead of starting a second program.
    public void ShowFromSecondLaunch(string? link = null)
    {
        _vm?.Log("INFO", "app", link is null ? "Повторный запуск программы: показываю окно уже работающей копии" : "Нажата быстрая ссылка: показываю окно уже работающей копии");
        AppWindow.Show(); if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } p) p.Restore(); Activate();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this); ForegroundWindow.Bring(hwnd);   // a bare Activate() from a background signal does nothing visible: the foreground is taken the way Windows allows (the second start handed the right over)
        _vm?.Log("INFO", "app", $"Окно показано{(ForegroundWindow.IsForeground(hwnd) ? " и стало активным" : ", но Windows не отдала ему передний план")}");
        if (link is not null) OpenLink(link);
    }
    /// A tapped link: the window is on the screen and nothing of the introduction covers it.
    async void OpenLink(string link)
    {
        try { if (_vm!.Tour.Active) _vm.Tour.Close(); await _vm.OpenLinkAsync(link); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { _vm?.Log("WARN", "app", "Быстрая ссылка не открыта: на экране уже есть вопрос. " + e.Message); _vm?.ShowToast("Закройте открытый вопрос и нажмите ссылку ещё раз"); }
    }
    static readonly System.Collections.Concurrent.ConcurrentDictionary<System.Reflection.MethodInfo, string> CallbackNames = new();
    static string NameOf(Action a) => CallbackNames.GetOrAdd(a.Method, m => { var t = m.DeclaringType; while (t?.DeclaringType is not null && t.Name.StartsWith('<')) t = t.DeclaringType; return $"{t?.Name}.{m.Name}"; });
    void Guarded(Action a)
    {
        using var span = Kvn.Domain.Tracing.Begin("окно", NameOf(a), detailMs: 30);   // what the window thread runs for the view model: a slow one names itself, and so does the one a stall finds it in
        try { a(); }
        catch (Exception e) { try { Kvn.Services.Reports.AppErrors.NoteCrash(e, survived: true, window: true); _vm?.Log("ERROR", "app", "ошибка в обработчике окна: " + e.GetType().Name + ": " + e.Message + " | " + string.Join(" < ", (e.StackTrace ?? "").Split('\n').Take(6).Select(l => l.Trim()))); } catch (Exception) { } }
    }

    async Task ShootAll(string dir)
    {
        
        
        Directory.CreateDirectory(dir); string theme = Arg("--theme") ?? "light";
        if (Environment.GetEnvironmentVariable("KVN_SHOT_NOTES") is { Length: > 0 } notes && File.Exists(notes)) _vm.Updates.PreviewNotes(File.ReadAllText(notes));
        // Screenshot runs only: every third row that has a real stored ping is drawn as a ping taken through the tunnel (the mark is a flag on the row; no tunnel is up while photographing).
        // The pings checked live during the run reset the mark, so it is laid again right before the list page is photographed; the small number is the connected row's own stored ping (render only).
        void MarkVia() { if (Environment.GetEnvironmentVariable("KVN_SHOT_VIA") != "1") return; int n = 0, leg = _vm.All.FirstOrDefault(x => x.IsCurrent)?.Ping is int c and > 0 and < 9999 ? c : 0; foreach (var r in _vm.All.Where(x => x.Ping is > 0 and < 9999 && !x.IsCurrent)) if (n++ % 3 == 0) { r.PingViaTunnel = true; r.PingLeg = leg; } }
        MarkVia();
        if (Environment.GetEnvironmentVariable("KVN_SHOT_TRAY") == "1")
        {
            await Task.Delay(1500);
            { var tm = new Kvn.Ui.TrayMenuWindow(_vm, () => { }, () => { }); await tm.ShotAsync(Path.Combine(dir, $"{theme}-tray-off.png"), new System.Drawing.Point(900, 800)); tm.Close(); }
            { var tm = new Kvn.Ui.TrayMenuWindow(_vm, () => { }, () => { }); var da = Microsoft.UI.Windowing.DisplayArea.Primary; var wa = da.WorkArea; var ob = da.OuterBounds;
              var lines = new List<string> { $"screen {ob.Width}x{ob.Height}, work area {wa.X},{wa.Y} {wa.Width}x{wa.Height} (taskbar takes the rest)" };
              foreach (var pt in new[] { new System.Drawing.Point(wa.X + wa.Width - 120, wa.Y + wa.Height + Math.Max(4, (ob.Height - wa.Height) / 2)), new System.Drawing.Point(wa.X + wa.Width - 120, wa.Y + wa.Height + 2), new System.Drawing.Point(wa.X + 10, wa.Y + wa.Height + 6), new System.Drawing.Point(wa.X + wa.Width / 2, wa.Y - 4), new System.Drawing.Point(wa.X + wa.Width + 4, wa.Y + wa.Height / 2), new System.Drawing.Point(wa.X - 2, wa.Y + 40) })
                  lines.Add(await tm.PlacementAsync(pt));
              File.WriteAllLines(Path.Combine(dir, $"{theme}-tray-placement.txt"), lines); tm.Close(); }
            _vm.ConnectCmd.Execute(null); await Task.Delay(700);
            { var tm = new Kvn.Ui.TrayMenuWindow(_vm, () => { }, () => { }); await tm.ShotAsync(Path.Combine(dir, $"{theme}-tray-connecting.png"), new System.Drawing.Point(900, 800)); tm.Close(); }
            await Task.Delay(5000);
            { var tm = new Kvn.Ui.TrayMenuWindow(_vm, () => { }, () => { }); await tm.ShotAsync(Path.Combine(dir, $"{theme}-tray-connected.png"), new System.Drawing.Point(900, 800)); tm.Close(); }
            return;
        }
        if (Environment.GetEnvironmentVariable("KVN_BIGLIST") is { Length: > 0 } bigText && int.TryParse(bigText, out var bigCount))
        {   // how long the real server page takes to open and to react with this many servers (names of the owner's state from the corpus, distinct addresses); every phase is timed to «the UI is idle again»
            var log = Path.Combine(dir, "biglist.log"); Directory.CreateDirectory(dir);
            async Task<double> UntilIdle(Action act)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew(); var idle = new TaskCompletionSource(); act();
                DispatcherQueue.Post(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => idle.TrySetResult()); await idle.Task; return clock.Elapsed.TotalMilliseconds;
            }
            void Note(string what, double ms) => File.AppendAllText(log, $"{bigCount} servers, {what}: {ms:0} ms\n");
            // memory of THIS process at a phase boundary (owner 2026-12-02: «Windows memory with a big subscription»): private bytes as the system counts them, then the managed heap after a forced full collection
            void Mem(string when) { var me = System.Diagnostics.Process.GetCurrentProcess(); me.Refresh(); double priv = me.PrivateMemorySize64 / 1048576.0, ws = me.WorkingSet64 / 1048576.0; GC.Collect(2, GCCollectionMode.Forced, true); GC.WaitForPendingFinalizers(); File.AppendAllText(log, $"{bigCount} servers, MEMORY {when}: private {priv:0} MB, working set {ws:0} MB, managed heap after GC {GC.GetTotalMemory(true) / 1048576.0:0.0} MB\n"); }
            Mem("at start, before the list");
            var names = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("KVN_BIGLIST_NAMES")!)).RootElement.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).Where(n => n.Trim().Length > 0).ToList();
            string[] protos = { "VLESS WS", "VLESS gRPC", "VLESS Reality", "Hysteria2", "AmneziaWG", "VMess" }, countries = { "de", "nl", "fi", "ru", "pl", "us", "se", "gb" };
            Open("dashboard"); await Task.Delay(1200);
            _vm.All.Clear(); _vm.All.AddRange(Enumerable.Range(0, bigCount).Select(i => new Kvn.Core.ServerItem { Id = i, Name = names[i % names.Count], Country = countries[i % countries.Length], Group = "Подписка " + (i % 4), Proto = protos[i % protos.Length], Core = i % 6 == 3 ? "Hysteria" : "Xray", Address = "h" + i + ".example", Ping = i % 5 == 0 ? 0 : 20 + i % 300 }));
            Note("the view-model builds the rows (group by country + type)", await UntilIdle(() => _vm.Cfg.GroupBy = "country+type")); Note("rows in the list", _vm.Rows.Count); Mem("list built, page not opened");
            Note("open the page the first time, until idle", await UntilIdle(() => Open("servers/list")));
            File.AppendAllText(log, $"{bigCount} servers, ROW HANDLER of the page after the first open: {Kvn.Ui.Pages.ServersPage.RowHandlerTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0} ms in {Kvn.Ui.Pages.ServersPage.RowHandlerCalls} calls, {Kvn.Ui.Pages.ServersPage.RowsRealized} rows realized\n");
            await Task.Delay(800); Mem("servers page opened once");
            if (true)
            { var variantDir = Environment.GetEnvironmentVariable("KVN_ROW_VARIANTS") ?? "";   // which part of the row makes it slow: every variant of the real row template, the same reset (a search and its clearing) three times
                ListView? FindTable(DependencyObject? o) { if (o is null) return null; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if (c is ListView lv && lv.Name == "Table") return lv; if (FindTable(c) is { } r) return r; } return null; }
                var table = FindTable(Host.Content as DependencyObject);
                async Task<double> ResetAverage() { double sum = 0; for (int k = 0; k < 5; k++) { sum += await UntilIdle(() => _vm.Search = "vless"); sum += await UntilIdle(() => _vm.Search = ""); await Task.Delay(200); } return sum / 10; }
                async Task Warm() { for (int k = 0; k < 3; k++) { await UntilIdle(() => _vm.Search = "vless"); await UntilIdle(() => _vm.Search = ""); await Task.Delay(200); } }
                await Warm(); File.AppendAllText(log, $"{bigCount} servers, SHIPPED template (the page's own), warm: {await ResetAverage():0} ms per reset\n");
                foreach (var file in variantDir.Length == 0 ? Array.Empty<string>() : Directory.GetFiles(variantDir, "*.xaml").OrderBy(f => f).ToArray())
                {
                    if (table is null) { File.AppendAllText(log, "no table found\n"); break; }
                    table.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(File.ReadAllText(file)); await Task.Delay(600);
                    await Warm(); File.AppendAllText(log, $"{bigCount} servers, VARIANT {Path.GetFileNameWithoutExtension(file)}: {await ResetAverage():0} ms per reset\n");
                }
            }
            {   // owner 2026-12-03: «the Servers, Subscriptions and History pages lag when they open»: each page opened from the dashboard, the first time (cold) and three more times (warm), until idle
                foreach (var page in new[] { "servers/list", "servers/subs", "history", "servers/list" })
                {
                    var times = new List<double>(); for (int k = 0; k < 4; k++) { await UntilIdle(() => Open("dashboard")); await Task.Delay(300); times.Add(await UntilIdle(() => Open(page))); await Task.Delay(300); }
                    File.AppendAllText(log, $"{bigCount} servers, OPEN {page} from the dashboard until idle: first {times[0]:0} ms, then {string.Join(" / ", times.Skip(1).Select(t => t.ToString("0")))} ms\n");
                }
            }
            Mem("after the search resets"); Note("go to the dashboard and back to the page, until idle", await UntilIdle(() => Open("dashboard")) + await UntilIdle(() => Open("servers/list"))); Mem("after dashboard and back");
            for (int block = 1; block <= 5; block++)   // does the private memory plateau (a one-time warm-up of composition surfaces) or keep growing with every navigation (a leak)?
            {
                for (int round = 0; round < 10; round++) { await UntilIdle(() => Open("dashboard")); await UntilIdle(() => Open("servers/list")); }
                Mem($"after {block * 10} more dashboard-and-back rounds");
            }
            await Task.Delay(800); await Save(Path.Combine(dir, $"{theme}-biglist.png"));
            Note("one keystroke in the search box (\"vless\"), until idle", await UntilIdle(() => _vm.Search = "vless")); Note("search cleared, until idle", await UntilIdle(() => _vm.Search = ""));
            Note("expand/collapse all, until idle", await UntilIdle(() => _vm.CollapseAllCmd.Execute(null)) + await UntilIdle(() => _vm.ExpandAllCmd.Execute(null)));
            Note("scroll to the end of the list, until idle", await UntilIdle(() => { var sv = FindScroll(Host.Content as DependencyObject); sv?.ChangeView(null, sv.ScrollableHeight, null, true); }));
            {   // dragging the edge of the protocol column: what ONE pointer move costs (the model change, the save and the layout of the page), 60 moves back and forth, persistence on as in the real app
                _vm.EnablePersistenceForMeasurement(Path.Combine(dir, "settings-drag.json")); var cols = _vm.Columns; var c = cols.Proto;
                var right = new List<(Kvn.Core.ColumnState Col, double W)> { (cols.Address, cols.Address.Width), (cols.Ping, cols.Ping.Width), (cols.ToServer, cols.ToServer.Width), (cols.Speed, cols.Speed.Width) }; double startW = c.Width;
                var steps = new List<double>(); for (int i = 0; i < 60; i++) { double dx = i % 2 == 0 ? 40 : -40; steps.Add(await UntilIdle(() => Kvn.Ui.Pages.ServersPage.ApplyDrag(cols, c, startW, right, dx))); }
                steps.Sort(); File.AppendAllText(log, $"{bigCount} servers, DRAG of a column edge, one pointer move until idle: median {steps[steps.Count / 2]:0.0} ms, 95th {steps[(int)(steps.Count * 0.95)]:0.0} ms, worst {steps[^1]:0.0} ms ({1000.0 / Math.Max(1, steps[steps.Count / 2]):0} moves per second at the median)\n");
            }
            {   // opening the Logs page from another page with a full journal (owner 2026-12-07: 0.2-0.7 s hitches on opening it), and what new lines cost while the page is closed
                // real journal lines are long (core output, stall reports with module chains): the length is what the row's text layout pays for
                string tail = string.Concat(Enumerable.Repeat(" [1207/171236.654:INFO:net\\tools\\naive\\naive_connection.cc:286] Connection 1703 to 8.8.8.8:53 via HTTPS v42.example.net:443; окно было в (снимков 9): d3d11 ← ntdll ← dcomp ← ucrtbase ← dcomp 33%", 6));
                void Lines(int n, int r) { for (int i = 0; i < n; i++) _vm.Log("INFO", "bench", $"строка журнала {r}/{i}:{tail}"); }
                var opens = new List<double>(); var closed = new List<double>();
                for (int round = 0; round < 6; round++) { Open("dashboard"); await Task.Delay(700); Lines(120, round); closed.Add(await UntilIdle(() => _vm.FlushLogsNow())); await Task.Delay(300); opens.Add(await UntilIdle(() => Open("logs"))); await Task.Delay(500); }
                opens.Sort(); closed.Sort();
                File.AppendAllText(log, $"{bigCount} servers, JOURNAL page opened with a full journal, until idle: median {opens[opens.Count / 2]:0} ms, worst {opens[^1]:0} ms\n");
                File.AppendAllText(log, $"{bigCount} servers, JOURNAL 120 lines while the page is CLOSED, flush until idle: median {closed[closed.Count / 2]:0} ms, worst {closed[^1]:0} ms\n");
            }
            {   // a burst of journal lines into the OPEN Logs page (a connect writes hundreds): the flush on the window thread and the list reacting to it, until idle
                Open("logs"); await Task.Delay(1200); var times = new List<double>();
                for (int round = 0; round < 6; round++) { for (int i = 0; i < 400; i++) _vm.Log("INFO", "bench", $"строка журнала {round}/{i}: подключение, разбор ответа, проверка связи"); times.Add(await UntilIdle(() => _vm.FlushLogsNow())); await Task.Delay(300); }
                times.Sort(); File.AppendAllText(log, $"{bigCount} servers, JOURNAL burst of 400 lines into the open Logs page, flush until idle: median {times[times.Count / 2]:0} ms, worst {times[^1]:0} ms\n");
            }
            Mem("at the end (after the journal burst)"); File.AppendAllText(log, "done\n"); _exiting = true; _vm.Shutdown(); _tray.Dispose(); EndProcess(); return;
        }
        if (Environment.GetEnvironmentVariable("KVN_SHOT_ROWS") == "1")
        {   // the rows of the server list through a real connection and a real switch: off, connecting, connected (green, in its own place), switching (amber + line), switched
            Open("servers/list"); await Task.Delay(1500); var firstRows = _vm.Rows.Where(r => r.Server != null).Take(8).ToList();
            async Task Shot(string name, int wait) { await Task.Delay(wait); await Save(Path.Combine(dir, $"{theme}-rows-{name}.png")); File.AppendAllText(Path.Combine(dir, "rows.log"), $"{name}: state={_vm.State} current={_vm.CurrentServer?.Name} flags={string.Join(",", _vm.All.Where(x => x.IsCurrent || x.IsTarget).Select(x => (x.IsCurrent ? "green:" : "amber:") + x.Name + ":" + x.ConnectProgress.ToString("0.00")))}\n"); }
            await Shot("1-off", 0);
            _vm.SelectedRow = firstRows[2]; _vm.ConnectSelectedCmd.Execute(null); await Shot("2-connecting", 250); await Shot("3-connecting-later", 500);
            for (int i = 0; i < 40 && _vm.State != Kvn.Core.ConnState.On; i++) await Task.Delay(250);
            await Shot("4-connected", 600);
            _vm.SelectedRow = firstRows[4]; _vm.ConnectSelectedCmd.Execute(null); await Shot("5-switching", 150);
            for (int i = 0; i < 40 && !(_vm.State == Kvn.Core.ConnState.On && _vm.All.Any(x => x.IsCurrent && x.Name == firstRows[4].Server!.Name)); i++) await Task.Delay(250);
            await Shot("6-switched", 500);
            return;
        }
        if (Environment.GetEnvironmentVariable("KVN_SOAK_MIN") is { Length: > 0 } soakText && double.TryParse(soakText, out var soakMinutes))
        {   // memory soak (tools/win10_scene_memory.ps1): connected, dashboard open, a trickle of traffic for N minutes; the private memory of the process every 15 s, and after a full collection at the end (garbage waiting for the collector against memory really kept)
            Open("dashboard"); await Task.Delay(1200); var soakRows = _vm.Rows.Where(r => r.Server != null).Take(6).ToList(); _vm.SelectedRow = soakRows[2]; _vm.ConnectSelectedCmd.Execute(null);
            for (int i = 0; i < 60 && _vm.State != Kvn.Core.ConnState.On; i++) await Task.Delay(250);
            using var self = System.Diagnostics.Process.GetCurrentProcess(); var soakLog = Path.Combine(dir, "soak.log"); var started = DateTime.UtcNow; int tick = 0;
            string Line(string label) { self.Refresh(); return $"{(DateTime.UtcNow - started).TotalSeconds:0} s {label}: private {self.PrivateMemorySize64 / 1048576.0:0.0} MB, working {self.WorkingSet64 / 1048576.0:0.0} MB, managed {GC.GetTotalMemory(false) / 1048576.0:0.0} MB, gc {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}, frames {Kvn.Ui.Controls.ConnectionScene.FramesDrawn}, state {_vm.State}"; }
            File.AppendAllText(soakLog, Line("start") + "\n");
            while ((DateTime.UtcNow - started).TotalMinutes < soakMinutes) { _vm.PreviewTraffic(0.4, 0.1); await Task.Delay(220); if (++tick % 68 == 0) File.AppendAllText(soakLog, Line("run") + "\n"); }   // 68 ticks of 220 ms: about every 15 s
            File.AppendAllText(soakLog, Line("end, before a full collection") + "\n"); GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); await Task.Delay(1500); File.AppendAllText(soakLog, Line("end, after a full collection") + "\n"); return;
        }
        if (Environment.GetEnvironmentVariable("KVN_SHOT_SCENE") == "1")
        {   // the dashboard picture through a real connection at different traffic speeds (a screenshot of an animation: each speed is given time for the smoothed levels and the phases to settle)
            Open("dashboard"); await Task.Delay(1200); var first = _vm.Rows.Where(r => r.Server != null).Take(6).ToList(); _vm.SelectedRow = first[2]; _vm.ConnectSelectedCmd.Execute(null);
            for (int i = 0; i < 40 && _vm.State != Kvn.Core.ConnState.On; i++) await Task.Delay(250);
            foreach (var (name, down, up) in new[] { ("0-idle", 0.0, 0.0), ("1-trickle", 0.4, 0.1), ("2-browsing", 6.0, 1.0), ("3-download", 60.0, 4.0), ("4-saturated", 380.0, 40.0) })
            {
                for (int k = 0; k < 14; k++) { if (down >= 6 && _vm.Flows.Count == 0) _vm.ShowRecordedFlowsForRender(Environment.GetEnvironmentVariable("KVN_SHOT_FLOWS")); _vm.PreviewTraffic(down, up); await Task.Delay(220); }   // the recorded connections are put back whenever a reconnect cleared them   // the dashboard samples the VM every frame: hold the preview for a few seconds so the smoothing settles
                await Save(Path.Combine(dir, $"{theme}-scene-{name}.png")); File.AppendAllText(Path.Combine(dir, "scene.log"), $"{name}: down={down} up={up} state={_vm.State}\n");
            }
            // the two settings of the picture (2026-12-25): kilobits at 40 kbit/s and at full speed, then only the numbers without the dial
            foreach (var (name, dial, unit, down, up) in new[] { ("6-kbit-slow", true, 1, 0.04, 0.012), ("7-kbit-fast", true, 1, 943.0, 40.0), ("8-numbers-kbit", false, 1, 0.04, 0.012), ("9-numbers-mbit", false, 0, 60.0, 4.0) })
            {
                _vm.Cfg.SpeedDial = dial; _vm.Cfg.SpeedUnitIndex = unit; for (int k = 0; k < 14; k++) { _vm.PreviewTraffic(down, up); await Task.Delay(220); }
                await Save(Path.Combine(dir, $"{theme}-scene-{name}.png"));
            }
            _vm.Cfg.SpeedDial = true; _vm.Cfg.SpeedUnitIndex = 0;
            Open("settings/general"); await Task.Delay(1500); await ShowTextOnPage("Единицы скорости"); await Save(Path.Combine(dir, $"{theme}-settings-speed.png"));   // the rows of these two settings
            Open("logs"); await Task.Delay(900); _vm.ShowProblemsForShot(); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-logs.png")); Open("dashboard"); await Task.Delay(900);
            // the server stopped answering under this connection (owner 2026-12-22): the header, the scene, the hint, the notice and the tray popup
            _vm.PreviewSilent(true); for (int k = 0; k < 14; k++) { _vm.PreviewTraffic(0, 0); await Task.Delay(220); }
            await Save(Path.Combine(dir, $"{theme}-scene-5-silent.png")); File.AppendAllText(Path.Combine(dir, "scene.log"), $"5-silent: key={_vm.StateKey} text={_vm.StateText}\n");
            { var tm = new Kvn.Ui.TrayMenuWindow(_vm, () => { }, () => { }); await tm.ShotAsync(Path.Combine(dir, $"{theme}-scene-5-silent-tray.png"), new System.Drawing.Point(900, 800)); tm.Close(); }
            _vm.Shutdown(); EndProcess();   // as the app itself ends: Environment.Exit on the window thread fails fast inside CoreMessaging.dll
        }
        if (Environment.GetEnvironmentVariable("KVN_SHOT_README") == "1")
        {   /* the pictures of the public README: the real app and a real tunnel with real traffic, but every server is shown under a placeholder name and address (MainVM.AnonymiseForRender) */
            _vm.AnonymiseForRender(); Open("dashboard"); await Task.Delay(1200); var rmRows = _vm.Rows.Where(r => r.Server != null).Take(6).ToList(); _vm.SelectedRow = rmRows[2]; _vm.ConnectSelectedCmd.Execute(null);
            for (int i = 0; i < 60 && _vm.State != Kvn.Core.ConnState.On; i++) await Task.Delay(250);
            using var stopRm = new CancellationTokenSource(); var handlerRm = new HttpClientHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{_vm.Cfg.ProxyHttpPort}"), UseProxy = true }; using var httpRm = new HttpClient(handlerRm) { Timeout = TimeSpan.FromSeconds(60) };
            var workersRm = new[] { "https://speed.cloudflare.com/__down?bytes=300000000", "https://speed.cloudflare.com/__down?bytes=300000001", "https://www.wikipedia.org/", "https://github.com/" }.Select((u, n) => Task.Run(async () => { var buf = new byte[65536]; while (!stopRm.IsCancellationRequested) { try { using var resp = await httpRm.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, stopRm.Token); using var st = await resp.Content.ReadAsStreamAsync(stopRm.Token); while (await st.ReadAsync(buf, stopRm.Token) > 0) { } } catch (Exception) { } if (n >= 2) await Task.Delay(1500, CancellationToken.None); } })).ToList();
            for (int i = 0; i < 40 && _vm.DownValue < 5; i++) await Task.Delay(500);   /* wait for real throughput, then let the wave and the beads settle */
            await Task.Delay(5000); _vm.ClearToastsForRender(); await Task.Delay(400); await ShowTextOnPage("Панель"); await Save(Path.Combine(dir, $"{theme}-readme-dashboard.png"));
            Open("servers/list"); await Task.Delay(1500); _vm.ClearToastsForRender(); await Save(Path.Combine(dir, $"{theme}-readme-servers.png"));
            stopRm.Cancel(); try { await Task.WhenAll(workersRm); } catch (Exception) { }
            return;
        }
        if (Environment.GetEnvironmentVariable("KVN_SHOT_LIVE") == "1")
        {   /* the dashboard through a REAL connection and REAL traffic: the harness downloads through the tunnel's own HTTP proxy, nothing is previewed or replayed, so the wave, the beads and the live connections are what the core really reports */
            Open("dashboard"); await Task.Delay(1200); var liveRows = _vm.Rows.Where(r => r.Server != null).Take(6).ToList(); _vm.SelectedRow = liveRows[2]; _vm.ConnectSelectedCmd.Execute(null);
            for (int i = 0; i < 60 && _vm.State != Kvn.Core.ConnState.On; i++) await Task.Delay(250);
            if (Environment.GetEnvironmentVariable("KVN_SHOT_LIVE_PING") == "1") for (int i = 0; i < 400 && !_vm.HasServerPing; i++) await Task.Delay(250);   // the picture after the first own ping (25-70 s after the connect): «задержка N мс» under the server
            var liveLog = Path.Combine(dir, "live.log"); File.AppendAllText(liveLog, $"state={_vm.State} proxy={_vm.Cfg.ProxyHttpPort}\n");
            using var stop = new CancellationTokenSource(); var handler = new HttpClientHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{_vm.Cfg.ProxyHttpPort}"), UseProxy = true }; using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
            var urls = new[] { "https://speed.cloudflare.com/__down?bytes=300000000", "https://speed.cloudflare.com/__down?bytes=300000001", "https://www.google.com/", "https://www.wikipedia.org/", "https://github.com/", "https://www.youtube.com/" };
            var workers = urls.Select((u, n) => Task.Run(async () => { var buf = new byte[65536]; while (!stop.IsCancellationRequested) { try { using var resp = await http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, stop.Token); using var st = await resp.Content.ReadAsStreamAsync(stop.Token); while (await st.ReadAsync(buf, stop.Token) > 0) { } } catch (Exception) { } if (n >= 2) await Task.Delay(1500, CancellationToken.None); } })).ToList();
            for (int k = 0; k < 6; k++) { await Task.Delay(2600); await Save(Path.Combine(dir, $"{theme}-live-{k}.png")); File.AppendAllText(liveLog, $"k={k} state={_vm.State} flows={_vm.Flows.Count} down={_vm.DownValue} up={_vm.UpValue}\n"); }
            stop.Cancel(); try { await Task.WhenAll(workers); } catch (Exception) { }
            File.AppendAllText(liveLog, "--- the app journal of the run (last 60 lines) ---\n" + string.Join("\n", _vm.LogVisible.TakeLast(60).Select(l => $"{l.Time} {l.Level} {l.Source}: {l.Text}")) + "\n");
            return;
        }
        if (Environment.GetEnvironmentVariable("KVN_SHOT_APPS") == "1")
        {   /* the «Программы» page and the dashboard block through a REAL connection: real programs of the machine (curl, PowerShell, Edge) download through the tunnel's own HTTP proxy, so the
               names, icons, routes and sites are what the core reports for them; nothing is previewed */
            _vm.AttachHistoryForShot(); Open("dashboard"); await Task.Delay(1200); var appRows = _vm.Rows.Where(r => r.Server != null).Take(6).ToList(); _vm.SelectedRow = appRows[2]; _vm.ConnectSelectedCmd.Execute(null);
            for (int i = 0; i < 60 && _vm.State != Kvn.Core.ConnState.On; i++) await Task.Delay(250);
            var appLog = Path.Combine(dir, "apps.log"); var px = $"http://127.0.0.1:{_vm.Cfg.ProxyHttpPort}"; File.AppendAllText(appLog, $"state={_vm.State}\n");
            var started = new List<System.Diagnostics.Process>();
            void Run(string file, string args) { try { if (File.Exists(file) || !file.Contains('\\')) { var pr = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true }); if (pr is not null) started.Add(pr); File.AppendAllText(appLog, $"started {Path.GetFileName(file)}\n"); } } catch (Exception e) { File.AppendAllText(appLog, $"{file}: {e.Message}\n"); } }
            Run(@"C:\Windows\System32\curl.exe", $"-s -L -o NUL -x {px} https://github.com/git-for-windows/git/releases/download/v2.47.1.windows.1/Git-2.47.1-64-bit.exe");
            Run(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", $"-NoProfile -Command \"while($true){{ try {{ Invoke-WebRequest -UseBasicParsing -Proxy {px} https://www.wikipedia.org/ | Out-Null; Invoke-WebRequest -UseBasicParsing -Proxy {px} https://github.com/ | Out-Null }} catch {{}}; Start-Sleep 1 }}\"");
            var edge = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"; var edgeData = Path.Combine(Path.GetTempPath(), "kvn-shot-edge");
            Run(edge, $"--headless=new --no-sandbox --disable-gpu --no-first-run --proxy-server={px} --user-data-dir=\"{edgeData}\" https://www.youtube.com/ https://www.google.com/");
            using var stopApps = new CancellationTokenSource(); using var own = new HttpClient(new HttpClientHandler { Proxy = new System.Net.WebProxy(px), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(60) };
            var ownWork = Task.Run(async () => { var buf = new byte[65536]; while (!stopApps.IsCancellationRequested) { try { using var r = await own.GetAsync("https://www.google.com/", HttpCompletionOption.ResponseHeadersRead, stopApps.Token); using var st = await r.Content.ReadAsStreamAsync(stopApps.Token); while (await st.ReadAsync(buf, stopApps.Token) > 0) { } } catch (Exception) { await Task.Delay(500); } } });
            await Task.Delay(14000);
            File.AppendAllText(appLog, $"alive={string.Join(", ", started.Select(pr => { try { return $"{pr.ProcessName}:{(pr.HasExited ? "exit " + pr.ExitCode : "running")}"; } catch (Exception) { return "?"; } }))}\n");
            { var sv = FindScroll(Host.Content as DependencyObject); sv?.ChangeView(null, sv.ScrollableHeight, null, true); await Task.Delay(900); }   // the block sits under the fold
            await Save(Path.Combine(dir, $"{theme}-apps-dashboard.png"));
            File.AppendAllText(appLog, $"top={string.Join(", ", _vm.Programs.Top.Select(t => $"{t.Title}[{(t.Path.Length > 0 ? "path" : "no path")}] {t.SpeedText} {t.TotalText}"))}\n");
            Open("programs"); await Task.Delay(4500); await Save(Path.Combine(dir, $"{theme}-apps-now.png"));
            if (_vm.Programs.Items.FirstOrDefault() is { } first) { first.Expanded = true; await Task.Delay(2500); await Save(Path.Combine(dir, $"{theme}-apps-details.png")); first.Expanded = false; }
            File.AppendAllText(appLog, $"items={string.Join(", ", _vm.Programs.Items.Select(t => $"{t.Title}:{t.RouteText}:{t.Hosts.Count} hosts"))}\n");
            stopApps.Cancel(); foreach (var pr in started) { try { pr.Kill(true); } catch (Exception) { } }
            try { await ownWork; } catch (Exception) { }
            _vm.ConnectCmd.Execute(null); for (int i = 0; i < 40 && _vm.State != Kvn.Core.ConnState.Off; i++) await Task.Delay(250); await Task.Delay(1500);
            _vm.Programs.PeriodIndex = 1; await Task.Delay(3000); await Save(Path.Combine(dir, $"{theme}-apps-24h.png"));
            File.AppendAllText(appLog, $"24h items={_vm.Programs.Items.Count} history: {_vm.HistoryCountsForShot()}\n");
            Open("settings/general"); await Task.Delay(1500); { var sv = FindScroll(Host.Content as DependencyObject); sv?.ChangeView(null, 0, null, true); await Task.Delay(700); } await Save(Path.Combine(dir, $"{theme}-settings-code.png"));   // the install code row (diagnostics, 2026-12-07)
            return;
        }
        if (Environment.GetEnvironmentVariable("KVN_SHOT_CHARTS") == "1")
        {   /* the traffic charts (2026-12-13) drawn from the traffic history of the shot data folder (a real history copied in by tools/win10_charts_shots.ps1),
               plus the «Куда ходит» copy button and the flags of the History sessions. Pointer hover cannot be simulated here: the hover card is shown by the e2e note instead. */
            _vm.History.PeriodIndex = 1; Open("history"); await Task.Delay(2500); await Save(Path.Combine(dir, $"{theme}-history-top.png"));
            await ShowTextOnPage("Трафик по дням"); await Task.Delay(600); await Save(Path.Combine(dir, $"{theme}-history-charts.png"));
            await ShowTextOnPage("Сессии"); await Task.Delay(600); await Save(Path.Combine(dir, $"{theme}-history-sessions.png"));
            Open("programs"); await Task.Delay(800); _vm.Programs.PeriodIndex = 3; _vm.Programs.Refresh();
            for (int i = 0; i < 48 && _vm.Programs.Items.Count == 0; i++) await Task.Delay(250);
            File.AppendAllText(Path.Combine(dir, "charts.log"), $"programs items={_vm.Programs.Items.Count}\n");
            if (_vm.Programs.Items.FirstOrDefault() is { } top) { top.Expanded = true; await Task.Delay(2500); await Save(Path.Combine(dir, $"{theme}-programs-details.png")); top.Expanded = false; }
            Environment.Exit(0);
        }
        if (int.TryParse(Environment.GetEnvironmentVariable("KVN_SHOT_MENU"), out _)) { await Task.Delay(1500); await ShootMenu(dir, theme); EndProcess(); }   // only the side menu
        if (Environment.GetEnvironmentVariable("KVN_SHOT_PAGES") == "1")
        {   // how fast every page opens (owner 2026-12-21): each section and tab twice (the first build, then a return), the times of the window's own measure in pages.log
            var keys = new List<string>(); foreach (var it in Kvn.Ui.Nav.Items) { if (it.Tabs is null) keys.Add(it.Key); else foreach (var t in it.Tabs) keys.Add(it.Key + "/" + t.Key); }
            if (Environment.GetEnvironmentVariable("KVN_SHOT_PAGES_WARM") == "1") await Task.Delay(12000);   // the warm-up after the start runs first
            foreach (var round in new[] { 1, 2 }) foreach (var k in keys) { Open(k); await Task.Delay(900); }
            File.WriteAllLines(Path.Combine(dir, "pages.log"), PageTimings.Select(p => $"{p.Key}\t{(p.First ? "first" : "again")}\tbuild {p.BuildMs:0}\tframe {p.TotalMs:0}"));
            Environment.Exit(0);
        }
        if (Environment.GetEnvironmentVariable("KVN_SHOT_TOAST") == "1")   // where the notifications stand: over the server list, over a page that fills the window, over the lowest rows of the settings
        {
            void Three() { _vm.ShowToast("Подключено · " + _vm.CurrentServer?.Name); _vm.ShowToast("Серверов, измеренных меньше часа назад: 12. Их числа оставлены как есть: сервер проверяется не чаще раза в час"); _vm.ShowToast("Ссылка скопирована", "Открыть", () => { }); }
            Open("servers/list"); await Task.Delay(2000); Three(); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-toast-list.png")); _vm.ClearToastsForRender();
            _vm.SelectedRow = _vm.Rows.FirstOrDefault(r => r.Server != null); _vm.DetailsCmd.Execute(null); await Task.Delay(1300); Three(); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-toast-full-page.png")); _vm.ClearToastsForRender(); CloseFullPage(); await Task.Delay(400);
            foreach (var (key, name) in new[] { ("dashboard", "dashboard"), ("routing/structure", "structure"), ("settings/general", "settings") }) { Open(key); await Task.Delay(1300); Three(); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-toast-{name}.png")); _vm.ClearToastsForRender(); }
            EndProcess(); return;
        }
        if (Environment.GetEnvironmentVariable("KVN_SHOT_LINES") == "1")   // only the pictures with the marks of the service and the complaint
        {
            Open("servers/subs"); await Task.Delay(1500); await Save(Path.Combine(dir, $"{theme}-subs-stored.png")); AppWindow.Resize(new Windows.Graphics.SizeInt32(1000, 760)); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-subs-stored-narrow.png")); AppWindow.Resize(new Windows.Graphics.SizeInt32(1300, 850)); await Task.Delay(600);
            _vm.PreviewSubscriptionCards(); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-subs-states.png"));   // the cards of the stored subscriptions, with the line of text the service sends
            foreach (var r in _vm.Services.Rows.Where(r => r.HasNote)) { r.Enabled = true; r.IsOwn = true; }   // the words of a service under its own server
            Open("servers/services"); await Task.Delay(1500); if (FindPage<Kvn.Ui.Pages.ServicesPage>(Root)?.PageScroll is { } noted) { noted.ChangeView(null, noted.ScrollableHeight, null, true); await Task.Delay(700); } await Save(Path.Combine(dir, $"{theme}-services-note.png"));
            Open("servers/list"); await Task.Delay(2000); await ShootLines(dir, theme);
            _vm.SelectedRow = _vm.Rows.Where(r => r.Server != null).Skip(4).FirstOrDefault(); _vm.DetailsCmd.Execute(null); await Task.Delay(1300); await Save(Path.Combine(dir, $"{theme}-server-details-service.png")); CloseFullPage(); await Task.Delay(400);
            _vm.SelectedRow = _vm.Rows.Where(r => r.Server != null).Skip(7).FirstOrDefault(); _vm.DetailsCmd.Execute(null); await Task.Delay(1300); await Save(Path.Combine(dir, $"{theme}-server-details-note.png")); CloseFullPage(); EndProcess(); return;   // the line PreviewLines gives the words of the service
        }
        if (Environment.GetEnvironmentVariable("KVN_SHOT_DIAG") == "1")
        {   /* the whole cycle of the diagnostics upload (docs/design/diagnostics-upload.md): a real built app presses «Отправить диагностику» against the live intake; the code it shows must
               be found by the admin lookup. Real journal lines are written first, so the upload carries a real tail. */
            Kvn.Services.Reports.DiagnosticsUpload.Enabled = true; _vm.Raise_UploadEnabledForShot();
            var diagLog = Path.Combine(dir, "diag.log"); Open("logs"); await Task.Delay(1500);
            _vm.SendDiagnosticsUploadCmd.Execute(null);
            for (int i = 0; i < 120 && (_vm.Uploading || !_vm.HasUploadNote); i++) await Task.Delay(250);
            File.AppendAllText(diagLog, $"code={_vm.InstallCode} note={_vm.UploadNote}\n");
            await Task.Delay(800); await Save(Path.Combine(dir, $"{theme}-diag-sent.png"));
            /* the live tail: an idle picture run writes no journal lines and an empty 30 s window sends nothing, so lines are written here while the shortened tail runs
               (KVN_DIAG_LIVE_SECONDS); it must end with «live tail finished» (the closing part, final=true) and never «stopped» (a refused part) */
            for (int i = 0; i < 60 && !_vm.LogVisible.Any(l => l.Source == "diag" && l.Text.Contains("live tail ")); i++) { _vm.LiveLineForShot($"строка живого хвоста {i}"); await Task.Delay(2500); }
            File.AppendAllText(diagLog, string.Join("\n", _vm.LogVisible.Where(l => l.Source == "diag").Select(l => $"{l.Time} {l.Level} {l.Text}")) + "\n");
            return;
        }
        if (Environment.GetEnvironmentVariable("KVN_SHOT_UPDATE") == "1")
        {
            Open("updates"); await Task.Delay(1200);
            _vm.Updates.PreviewBusy(0); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-update-looking.png"));
            _vm.Updates.PreviewBusy(0.27); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-update-27.png"));
            _vm.Updates.PreviewBusy(0.82); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-update-82.png"));
            _vm.Updates.PreviewStaged(); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-update-staged.png"));
            return;
        }
        await Task.Delay(1500); await Save(Path.Combine(dir, $"{theme}-dashboard-off.png"));
        if (_vm.All.FirstOrDefault() is { } breaksOn) { _vm.PreviewBreaks(breaksOn); Open("history"); await Task.Delay(1500); await Save(Path.Combine(dir, $"{theme}-history-breaks.png")); async Task End() { var sv = FindScroll(Host.Content as DependencyObject); sv?.ChangeView(null, sv.ScrollableHeight, null, true); await Task.Delay(700); } await End(); await Save(Path.Combine(dir, $"{theme}-history-breaks-end.png")); _vm.PreviewManyBreaks(); await Task.Delay(500); await End(); await Save(Path.Combine(dir, $"{theme}-history-breaks-many.png")); _vm.PreviewBreaksSent(Kvn.Services.Reports.ComplaintState.Accepted); await Task.Delay(600); await End(); await Save(Path.Combine(dir, $"{theme}-history-breaks-sent.png")); _vm.HistoryTab = 0; if (Environment.GetEnvironmentVariable("KVN_SHOT_ONLY") == "breaks") EndProcess(); _ = _vm.ShowServerDetails(breaksOn); await Task.Delay(1500); await Save(Path.Combine(dir, $"{theme}-server-quality.png")); CloseFullPage(); await Task.Delay(400); Open("dashboard"); await Task.Delay(900); }
        _vm.PreviewApplyWaits(true); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-dashboard-setting-waits.png")); _vm.PreviewApplyWaits(false); _vm.PreviewDrops("Playge · Rumax"); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-dashboard-drops.png")); _vm.PreviewDrops(""); _vm.PreviewFull("Hosilang", "Финляндия"); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-dashboard-full.png")); _vm.PreviewFull("", "");
        { var ask = _vm.Dialogs!.Confirm(Kvn.Core.MainVM.ApplyTitle, Kvn.Core.MainVM.ApplyText(1), Kvn.Core.MainVM.ApplyNow, Kvn.Core.MainVM.ApplyLater); await Task.Delay(900); await SaveDialogForShot(Path.Combine(dir, $"{theme}-setting-question.png")); _ = ask; }
        _vm.PreviewEnded(true); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-dashboard-ended.png")); _vm.PreviewEnded(false); await Task.Delay(300); { bool open = MenuPane.IsPaneOpen; MenuPane.IsPaneOpen = false; await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-nav-compact.png")); MenuPane.IsPaneOpen = open; await Task.Delay(500); } await ShootMenu(dir, theme);   /* the side menu folded to its icons (owner 2026-12-21) */ _vm.PreviewFailure(); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-dashboard-failure.png")); _vm.PreviewWaitingForNetwork(true); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-dashboard-waiting-network.png")); _vm.PreviewWaitingForNetwork(false); await Task.Delay(300); _vm.PreviewWaitingForNetwork(true, server: true); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-dashboard-waiting-server.png")); _vm.PreviewWaitingForNetwork(false); await Task.Delay(300); _vm.PreviewNoNetworkWindow(true); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-dashboard-no-network.png")); _vm.PreviewNoNetworkWindow(false); await Task.Delay(300); _vm.PreviewFamilyAdvice(true); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-dashboard-family-advice.png")); _vm.PreviewFamilyAdvice(false); _vm.PreviewFailure(); _vm.PreviewLeftLineToast(_vm.All.Count > 1 ? _vm.All[1].Name : "Hipofinki · Rufristal"); await Task.Delay(500); await Save(Path.Combine(dir, $"{theme}-toast-left-line.png")); _vm.PreviewReturnToast(_vm.All.Count > 0 ? _vm.All[0].Name : "Bebebebe · NaiveProxy"); await Task.Delay(500); await Save(Path.Combine(dir, $"{theme}-toast-return.png"));
        _vm.ConnectCmd.Execute(null); await Task.Delay(500); await Save(Path.Combine(dir, $"{theme}-dashboard-connecting.png"));
        await Task.Delay(2600);
        Open("dashboard"); await Task.Delay(900); await ScrollPageToEnd(); await Save(Path.Combine(dir, $"{theme}-dashboard-bottom.png"));
        Open("settings/general"); await Task.Delay(1500); await ShowTextOnPage("Код установки"); await Save(Path.Combine(dir, $"{theme}-settings-code.png"));   // the row of the install code: its words name what support sees
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1000, 760)); await Task.Delay(900); await ShowTextOnPage("Код установки"); await Save(Path.Combine(dir, $"{theme}-settings-code-narrow.png")); AppWindow.Resize(new Windows.Graphics.SizeInt32(1300, 850)); await Task.Delay(600);
        await ShowTextOnPage("IPv6 к серверу первым"); await Save(Path.Combine(dir, $"{theme}-settings-ipv6.png"));
        await ShowTextOnPage("Единицы скорости"); await Save(Path.Combine(dir, $"{theme}-settings-speed.png"));
        await ShowTextOnPage("Порты локального прокси"); await Save(Path.Combine(dir, $"{theme}-settings-proxy-auth-off.png"));
        _vm.Cfg.ProxyAuthEnabled = true; await Task.Delay(800); await ShowTextOnPage("Порты локального прокси"); await Save(Path.Combine(dir, $"{theme}-settings-proxy-auth-on.png")); bool sysBefore = _vm.Cfg.SystemProxy; _vm.Cfg.SystemProxy = false; await Task.Delay(800); await ShowTextOnPage("Порты локального прокси"); await Save(Path.Combine(dir, $"{theme}-settings-proxy-auth-active.png")); _vm.Cfg.SystemProxy = sysBefore; _vm.Cfg.ProxyAuthEnabled = false; _vm.Cfg.ProxyAuthPassword = "";
        // The page «Устройства»: every way to connect a device without the program, then the paired phone (DeviceShots); everything is undone after (a picture run never saves settings).
        { bool lanBefore = _vm.Cfg.LanProxy; var shareBefore = _vm.Cfg.ShareVpn; var phonesBefore = _vm.Cfg.SharedPhones; var kindBefore = _vm.Cfg.ShareKind; bool moreBefore = _vm.Devices.MoreShown;
          _vm.ClearToastsForRender(); await ShowTextOnPage("Порты локального прокси"); await Save(Path.Combine(dir, $"{theme}-settings-devices.png"));
          _vm.Cfg.ShareVpn = false; _vm.Share.Kind = "tv"; Open("devices"); await Task.Delay(1500); _vm.ClearToastsForRender(); await Task.Delay(400);
          foreach (var kind in new[] { "tv", "dns", "iphone" }) { _vm.Share.Kind = kind; await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-devices-{kind}-off.png")); }
          _vm.Share.On = true; foreach (var kind in new[] { "iphone", "computer" }) { _vm.Share.Kind = kind; await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-devices-{kind}.png")); }
          _vm.Cfg.TvDns = true; _vm.Share.Kind = "dns"; await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-devices-dns.png")); _vm.Cfg.TvDns = false;
          _vm.Share.Open = true; _vm.Share.Kind = "tv"; await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-devices-tv.png"));
          _vm.Cfg.SharedPhones = new List<Kvn.Services.Sharing.SharedPhone> { Kvn.Services.Sharing.PhoneShare.NewLogin("Телефон 1", DateTimeOffset.UtcNow) }; _vm.RefreshPhones(); if (!_vm.Devices.MoreShown) _vm.Devices.MoreCmd.Execute(null);
          await Task.Delay(500); await ScrollPageToEnd(); await Save(Path.Combine(dir, $"{theme}-devices-more.png")); if (_vm.Devices.MoreShown != moreBefore) _vm.Devices.MoreCmd.Execute(null);
          _vm.Cfg.SharedPhones = phonesBefore; _vm.RefreshPhones(); _vm.Cfg.LanProxy = lanBefore; _vm.Cfg.ShareVpn = shareBefore; _vm.Share.Kind = "phone";
          await DeviceShots.Take(_vm, Open, name => Save(Path.Combine(dir, $"{theme}-{name}.png")), ScrollPageToEnd); _vm.Share.Kind = kindBefore; Open("settings/general"); await Task.Delay(900); }
        await ShowTextOnPage("Не пускать трафик мимо VPN при замене сервера"); await Save(Path.Combine(dir, $"{theme}-settings-automation.png")); await ShowTextOnPage("Уходить с сервера, который не поднимается"); await Save(Path.Combine(dir, $"{theme}-settings-automation-lines.png")); await ScrollPageToEnd(); await Save(Path.Combine(dir, $"{theme}-settings-automation-2.png"));
        /* dependent rows: with the master switch OFF the rules that need it disappear, with only «Менять мёртвый сервер» OFF the dead-server rules disappear (owner 2026-12-01) */
        _vm.Cfg.AutoReconnect = false; await Task.Delay(700); Open("settings/general"); await Task.Delay(900); await ShowTextOnPage("Переподключаться самому"); await Save(Path.Combine(dir, $"{theme}-settings-reconnect-off.png"));
        _vm.Cfg.AutoReconnect = true; _vm.Cfg.AutoSwitch = false; await Task.Delay(700); Open("settings/general"); await Task.Delay(900); await ShowTextOnPage("Менять мёртвый сервер"); await Save(Path.Combine(dir, $"{theme}-settings-switch-off.png"));
        _vm.Cfg.AutoSwitch = true; await Task.Delay(300);
        Open("diag"); await Task.Delay(2600); await Save(Path.Combine(dir, $"{theme}-diag.png")); await ScrollPageToEnd(); await Save(Path.Combine(dir, $"{theme}-diag-bottom.png"));
        { var tm = new Kvn.Ui.TrayMenuWindow(_vm, () => { }, () => { }); await tm.ShotAsync(Path.Combine(dir, $"{theme}-tray-menu.png"), new System.Drawing.Point(900, 800)); tm.Close(); }
        _vm.Cfg.GroupSmart = true; _vm.Cfg.GroupBy = "country+type"; Open("servers/list"); await Task.Delay(1200); await Save(Path.Combine(dir, $"{theme}-servers-grouped.png"));
        _vm.Cfg.GroupBy = "type+country"; _vm.Cfg.GroupSmart = false; await Task.Delay(800); await Save(Path.Combine(dir, $"{theme}-servers-grouped-plain.png"));
        // a header click sorts by that column alone (owner 2026-12-04): one mark in the header, countries by their Russian name, the servers inside a country A to Z
        { var sortBefore = _vm.Cfg.SortBy; var groupBefore = _vm.Cfg.GroupBy; _vm.Cfg.GroupBy = ""; _vm.Cfg.SortBy = "name-,ping"; _vm.SortCmd.Execute("country"); await Task.Delay(800); await Save(Path.Combine(dir, $"{theme}-servers-sorted-country.png")); _vm.Cfg.SortBy = sortBefore; _vm.Cfg.GroupBy = groupBefore; await Task.Delay(300); }
        // A popup is not part of a render, so it is drawn as a card OVER the page it belongs to, where it really appears (owner 2026-12-01: a popup drawn as a page left huge empty strips at both sides; "I forbid ever making such empty spaces")
        async Task ShotOverlay(FrameworkElement card, string file)
        {
            var under = Host.Content; Host.Content = null; var layer = new Grid(); if (under is UIElement u) layer.Children.Add(u); layer.Children.Add(card); Host.Content = layer;
            await Task.Delay(1000); await Save(file); layer.Children.Clear(); Host.Content = under;
        }
        Open("servers/list"); await Task.Delay(900);
        await ShotOverlay(new Border { Style = (Style)Application.Current.Resources["Card"], Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SolidBackgroundFillColorSecondaryBrush"], Width = 440, Padding = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 78, 24, 0), Child = new ScrollViewer { MaxHeight = 640, Content = Kvn.Ui.Pages.ViewFlyout.Content(_vm) } }, Path.Combine(dir, $"{theme}-view-panel.png"));
        _vm.Cfg.GroupBy = "country+type"; _vm.Cfg.GroupSmart = true; _vm.Cfg.ListMode = "pages"; await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-servers-folders.png"));
        if (_vm.Cards.Count > 0) { _vm.OpenGroupCmd.Execute(_vm.Cards[0]); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-servers-folders-open.png")); }
        _vm.CountryFilter = _vm.All.Count > 0 ? _vm.All[0].Country : ""; _vm.Cfg.ListMode = "tree"; await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-servers-chips.png")); _vm.ClearFiltersCmd.Execute(null);
        _vm.ProtoFilter = Array.IndexOf(_vm.ProtoNames, "NaiveProxy"); await Task.Delay(700); await ShotOverlay(new Border { Style = (Style)Application.Current.Resources["Card"], Width = 172, Padding = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 96, 16, 0), Child = new ListView { ItemsSource = _vm.ProtoNames, SelectedIndex = _vm.ProtoFilter } }, Path.Combine(dir, $"{theme}-servers-protocols.png")); _vm.ProtoFilter = 0;   // the open list of the protocols (a real drop-down is not captured by RenderTargetBitmap)
        // the columns the person can choose: a narrower Protocol, Port / Transport / SNI shown, Address hidden
        Open("servers/list"); await Task.Delay(500); _vm.Columns.Load("{\"proto\":{\"w\":96,\"v\":true},\"port\":{\"w\":70,\"v\":true},\"transport\":{\"w\":100,\"v\":true},\"sni\":{\"w\":190,\"v\":true},\"address\":{\"w\":150,\"v\":false}}"); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-servers-columns.png")); _vm.Columns.Reset();
        _vm.Cfg.GroupBy = "source"; _vm.Cfg.GroupSmart = true;
        Open("servers/list"); await Task.Delay(900); _vm.PreviewMarks(0, 2, 3); FindScroll(Host.Content as DependencyObject)?.ChangeView(null, 0, null, true); await Task.Delay(500); await Save(Path.Combine(dir, $"{theme}-servers-marks.png")); await ShootLines(dir, theme); _vm.SelectedRow = _vm.Rows.FirstOrDefault(r => r.Server != null); _vm.DetailsCmd.Execute(null); await Task.Delay(1300); await Save(Path.Combine(dir, $"{theme}-server-details-page.png")); CloseFullPage(); await Task.Delay(400);
        _vm.PreviewHistory(_vm.SelectedRow?.Server); _vm.DetailsCmd.Execute(null); await Task.Delay(1500); { var sv = FindScroll(PageLayer as DependencyObject) ?? FindScroll(Host.Content as DependencyObject); sv?.ChangeView(null, 560, null, true); await Task.Delay(800); await Save(Path.Combine(dir, $"{theme}-server-details-history.png")); sv?.ChangeView(null, 1400, null, true); await Task.Delay(800); await Save(Path.Combine(dir, $"{theme}-server-details-history-list.png")); } CloseFullPage(); await Task.Delay(400);
        Open("servers/list"); await Task.Delay(700); _ = _vm.PreviewFindWorking(); await Task.Delay(1400); await Save(Path.Combine(dir, $"{theme}-find-working.png")); CloseFullPage(); await Task.Delay(400);
        if (_vm.Rows.FirstOrDefault(r => r.Server?.Proto.Contains("naive", StringComparison.OrdinalIgnoreCase) == true) is { } naive) { CloseFullPage(); _vm.SelectedRow = naive; _vm.DetailsCmd.Execute(null); await Task.Delay(1300); await Save(Path.Combine(dir, $"{theme}-server-details-naive.png")); CloseFullPage(); await Task.Delay(400); }   // whether UDP goes through
        Open("servers/subs"); await Task.Delay(900); _vm.SelectedSub ??= _vm.Subs.FirstOrDefault(); _vm.SubDetailsCmd.Execute(null); await Task.Delay(1300); await Save(Path.Combine(dir, $"{theme}-subscription-details-page.png")); CloseFullPage();
        {   // the row menu of a subscription with the two single-route refreshes (owner via vpnbot 2026-12-11), drawn over its page; then the notice when «через VPN» is asked with the VPN off
            Open("servers/subs"); await Task.Delay(900); _vm.SelectedSub ??= _vm.Subs.FirstOrDefault(); var menu = new StackPanel(); foreach (var i in Kvn.Ui.Pages.SubscriptionsPage.RowMenu(_vm)) menu.Children.Add(i);
            await ShotOverlay(new Border { Style = (Style)Application.Current.Resources["Card"], RequestedTheme = ((FrameworkElement)Content).ActualTheme, Width = 300, Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(330, 150, 0, 0), Child = menu }, Path.Combine(dir, $"{theme}-subs-row-menu.png"));
            if (_vm.IsOff) { _vm.UpdateSubViaVpnCmd.Execute(null); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-toast-sub-vpn-off.png")); _vm.ClearToastsForRender(); }
        } await Task.Delay(400); _vm.PreviewSubscriptionCards(); Open("servers/subs"); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-servers-subs-states.png"));
        Open("zapret/presets"); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-zapret-presets.png"));
        _vm.Zapret.Selected ??= _vm.Zapret.Presets.FirstOrDefault(); _vm.Zapret.EditCmd.Execute(null); await Task.Delay(1400); await Save(Path.Combine(dir, $"{theme}-zapret-preset-page.png")); if (Kvn.Ui.Controls.CodeView.Last is { } cv) { cv.Model.DocEnd(false); cv.Model.Type("\n--wf-t"); cv.Model.Type("c"); cv.ShowCompletionNow(); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-zapret-editor-completion.png")); }
        CloseFullPage(); await Task.Delay(400);
        _vm.Zapret.PickTcpCmd.Execute(null); await Task.Delay(1400); await Save(Path.Combine(dir, $"{theme}-zapret-strategy-page.png")); CloseFullPage(); await Task.Delay(400);
        _vm.OpenChartCmd.Execute(null); await Task.Delay(1200); await Save(Path.Combine(dir, $"{theme}-chart-full.png"));
        _overlay?.HoverAt(0.6); await Task.Delay(400); await Save(Path.Combine(dir, $"{theme}-chart-hover.png")); _vm.CloseChartCmd.Execute(null); await Task.Delay(300);
        _vm.ShowProblemsForShot();   // «Ошибки и предупреждения» of the Журнал page
        { var proxyShotSys = _vm.Cfg.SystemProxy; var proxyShotTun = _vm.Cfg.Tun; _vm.Cfg.Tun = false; _vm.Cfg.SystemProxy = false; Open("dashboard"); await Task.Delay(1500); await Save(Path.Combine(dir, $"{theme}-dashboard-sysproxy-off.png")); await ScrollPageToEnd(); await Task.Delay(400); await Save(Path.Combine(dir, $"{theme}-dashboard-sysproxy-off-bottom.png")); _vm.Cfg.SystemProxy = proxyShotSys; _vm.Cfg.Tun = proxyShotTun; await Task.Delay(300); }   // proxy mode with the Windows proxy off: the «Режим» card says so (owner 2026-12-06)
        foreach (var n in Kvn.Ui.Nav.Items)
            foreach (var tab in (IEnumerable<Kvn.Ui.Tab?>)(n.Tabs ?? new Kvn.Ui.Tab?[] { null }))
            {
                Open(tab == null ? n.Key : n.Key + "/" + tab.Key);
                await Task.Delay(n.Key == "dashboard" ? 1700 : 1000); if (tab?.Key == "list") { await Task.Delay(500); MarkVia(); await Task.Delay(300); }
                await Save(Path.Combine(dir, $"{theme}-{n.Key}{(tab == null ? "" : "-" + tab.Key)}.png"));
            }
        { // the config page: the real template with the mistakes a person makes (a wrong value, a field the core does not know), then the completion of a key
            Open("routing/config"); await Task.Delay(1400); var original = _vm.Routing.ConfigText;
            var broken = System.Text.RegularExpressions.Regex.Replace(original, "(\"level\"\\s*:\\s*)\"[a-z]+\"", "$1\"loud\"", System.Text.RegularExpressions.RegexOptions.None); broken = broken.Replace("\"log\": {", "\"log\": {\n    \"colour\": \"red\",", StringComparison.Ordinal);
            _vm.Routing.ConfigText = broken; await Task.Delay(1500); await Save(Path.Combine(dir, $"{theme}-config-errors.png"));
            _vm.Routing.ConfigText = original; await Task.Delay(900);
            if (EditorOf("singbox") is { } cv2) { int line = Enumerable.Range(0, cv2.Model.Buffer.LineCount).First(i => cv2.Model.Buffer.Line(i).Contains("\"log\"")); cv2.Model.MoveTo(new Kvn.Services.Editor.TextPos(line, cv2.Model.Buffer.Line(line).Length), false); cv2.Model.Type("\n    \"ou"); cv2.ShowCompletionNow(); await Task.Delay(800); await Save(Path.Combine(dir, $"{theme}-config-completion.png")); }
            _vm.Routing.ConfigText = original; await Task.Delay(500);
            // the same real template with two blocks folded and the word under the caret taken at several places at once (Ctrl+D), the minimap at the right edge
            if (EditorOf("singbox") is { } cv3)
            {
                cv3.FoldAtLineContaining("\"dns\""); cv3.FoldAtLineContaining("\"inbounds\"");
                int outbounds = Enumerable.Range(0, cv3.Model.Buffer.LineCount).First(i => cv3.Model.Buffer.Line(i).Contains("\"outbounds\""));   // a word that is not inside the folded blocks (a caret that enters a fold opens it)
                int tl = Enumerable.Range(outbounds, cv3.Model.Buffer.LineCount - outbounds).First(i => cv3.Model.Buffer.Line(i).Contains("\"type\"")); int ti = cv3.Model.Buffer.Line(tl).IndexOf("\"type\"") + 2;
                cv3.Model.MoveTo(new Kvn.Services.Editor.TextPos(tl, ti), false); cv3.Model.AddNextOccurrence(); for (int k = 0; k < 4; k++) cv3.Model.AddNextOccurrence();
                cv3.ScrollToTopForShot(); await Task.Delay(1200); await Save(Path.Combine(dir, $"{theme}-config-folds.png")); cv3.Model.ClearExtras();
            }
            Open("routing/bypass"); await Task.Delay(1000); _vm.Routing.BypassText = "# адреса игр и сервисов\n24.105.0.0/18\n104.16.0.0/13, 2606:4700::/32\n192.168.1.0/24\nexample.com\n999.1.1.1"; await Task.Delay(1500); await Save(Path.Combine(dir, $"{theme}-bypass-errors.png"));
        }
        if (_vm.Structure is { } st) { Open("routing/structure"); await Task.Delay(1200); st.Selected = st.Items.FirstOrDefault(); await Task.Delay(1200); await Save(Path.Combine(dir, $"{theme}-structure-rule.png")); st.Selected = st.Items.FirstOrDefault(r => r.Title.Contains("qbittorrent", StringComparison.OrdinalIgnoreCase)); await Task.Delay(1500); await Save(Path.Combine(dir, $"{theme}-structure-process-list.png")); File.AppendAllText(Path.Combine(dir, "structure.log"), $"selected={st.Selected?.Title}\n"); if (Host.Content is DependencyObject pageRoot) File.AppendAllText(Path.Combine(dir, "structure.log"), "on-screen multi-line boxes (lines): " + string.Join(", ", Descendants<TextBox>(pageRoot).Where(b => b.AcceptsReturn).Select(b => b.Text.Split('\r').Length)) + "\n");
            if (st.Form is { } fm) foreach (var g in fm.Groups) foreach (var r in g.Rows) File.AppendAllText(Path.Combine(dir, "structure.log"), $"field {r.Name} kind={r.Kind} textLines={r.Text.Split('\n').Length} item-value={(st.Selected?.Item.TryGetPropertyValue(r.Name, out var raw) == true ? (raw is System.Text.Json.Nodes.JsonArray ja ? "array[" + ja.Count + "]" : raw?.GetValueKind().ToString()) : "none")}\n"); st.SectionIndex = st.Sections.Count - 1; await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-structure-general.png")); }
        { // the popup layer is not captured by RenderTargetBitmap: draw the same list with the same template
            SearchBox.Text = "riga";
            var lv = new ListView { ItemsSource = Hits("riga"), ItemTemplate = (DataTemplate)Root.Resources["HitTemplate"], Width = 600, SelectionMode = ListViewSelectionMode.None };
            var card = new Border { Padding = new Thickness(8), Width = 620, Style = (Style)Application.Current.Resources["Card"], Child = lv, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 24, 0, 0) };
            card.HorizontalAlignment = HorizontalAlignment.Center; await ShotOverlay(card, Path.Combine(dir, $"{theme}-search-popup.png")); SearchBox.Text = "";
        }
        _vm.Tour.Start(); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-tour-intro.png"));
        for (int i = 0; i < 5; i++) _vm.Tour.Next(); await Task.Delay(1500); await Save(Path.Combine(dir, $"{theme}-tour-servers.png"));
        for (int i = 0; i < 2; i++) _vm.Tour.Next(); await Task.Delay(1500); await Save(Path.Combine(dir, $"{theme}-tour-connect.png")); _vm.Tour.Close(); await Task.Delay(300);
        // the real full pages (heading, back arrow, fields and the buttons under them), as the person sees them
        foreach (var (name, vm, title, ok) in new (string, object, string, string)[] { ("dlg-addserver", new AddServerVM(), "Добавить сервер", "Добавить"), ("dlg-sub", new SubVM { Url = "https://example.invalid/sub/abcdef" }, "Добавить подписку", "Добавить"), ("dlg-subsettings", new SubSettingsVM("0123456789abcdef0123456789abcdef") { Name = "Моя подписка", Url = "https://example.invalid/sub/abcdef", SendHwid = true, ProfileIndex = 1, Hwid = "short" }, "Параметры подписки", "Сохранить"), ("dlg-masking-custom", new MaskingCustomVM(Kvn.Masking.Custom.Text(Kvn.Masking.Presets.WireGuardDns().Masking)), "Свои настройки маскировки", "Применить") })
        {
            _ = ShowPage(title, DialogContent.For(vm), ok, "Отмена"); await Task.Delay(900); await Save(Path.Combine(dir, $"{theme}-{name}.png")); CloseFullPage(); await Task.Delay(300);
        }
        {   // the services: flags before the pinned server, and the picker drawn like the main server table (owner 2026-12-11: «flags everywhere», «show the servers like on the main screen»)
            var pinTo = _vm.All.Where(x => x.SlotCapable && x.Country.Length == 2).OrderBy(x => x.Ping <= 0 ? int.MaxValue : x.Ping).FirstOrDefault(); var pinsBefore = _vm.Cfg.ServiceSlotPins;
            var countriesBefore = _vm.Cfg.ServiceSlotCountries;
            if (pinTo != null) { _vm.Cfg.ServiceSlotPins = new Dictionary<string, string>(pinsBefore) { ["openai"] = pinTo.StoredId }; _vm.Cfg.ServiceSlotCountries = new Dictionary<string, string>(countriesBefore) { ["anthropic"] = pinTo.Country }; }
            _vm.Services.Refresh();
            var shown = new Dictionary<string, Kvn.Slots.ServiceMode> { ["openai"] = Kvn.Slots.ServiceMode.Own, ["anthropic"] = Kvn.Slots.ServiceMode.Own, ["gemini"] = Kvn.Slots.ServiceMode.Main, ["youtube"] = Kvn.Slots.ServiceMode.Own, ["discord"] = Kvn.Slots.ServiceMode.Main, ["battlenet"] = Kvn.Slots.ServiceMode.Main, ["steam"] = Kvn.Slots.ServiceMode.Direct };
            foreach (var r in _vm.Services.Rows) r.Show(shown.GetValueOrDefault(r.Id, Kvn.Slots.ServiceMode.Off));
            Open("servers/services"); await Task.Delay(1200); await Save(Path.Combine(dir, $"{theme}-services-pinned.png"));
            if (FindPage<Kvn.Ui.Pages.ServicesPage>(Root)?.PageScroll is { } servicesScroll) { servicesScroll.ChangeView(null, servicesScroll.ScrollableHeight, null, true); await Task.Delay(700); await Save(Path.Combine(dir, $"{theme}-services-bottom.png")); servicesScroll.ChangeView(null, 0, null, true); }
            if (_vm.Services.Rows.FirstOrDefault(r => r.Id == "openai") is { } ai) { _ = ShowPage($"Сервер для «{ai.Title}»", DialogContent.For(_vm.Services.BuildPick(ai)), "Закрепить", "Отмена"); await Task.Delay(1400); await Save(Path.Combine(dir, $"{theme}-services-pick.png")); CloseFullPage(); await Task.Delay(300); }
            // the person's own program: the picker with well-known names (never the programs of this machine), then its row on the page
            _ = ShowPage("Приложение через свой сервер", DialogContent.For(new AppPickVM { Items = new[] { new AppChoice("Firefox", "firefox.exe", ""), new AppChoice("qBittorrent", "qbittorrent.exe", ""), new AppChoice("VLC media player", "vlc.exe", "") } }), "Дальше", "Отмена"); await Task.Delay(1200); await Save(Path.Combine(dir, $"{theme}-services-own-pick.png")); CloseFullPage(); await Task.Delay(300);
            if (_vm.Services.AddApp("Firefox", "firefox.exe") is { } mine) { await Task.Delay(700); FindScroll(Host.Content as DependencyObject)?.ChangeView(null, 0, null, true); await Task.Delay(500); _vm.ClearToastsForRender(); await Save(Path.Combine(dir, $"{theme}-services-own.png")); mine.RemoveCmd.Execute(null); await Task.Delay(500); _vm.ClearToastsForRender(); }
            _vm.Cfg.ServiceSlotPins = pinsBefore; _vm.Cfg.ServiceSlotCountries = countriesBefore; _vm.Services.Refresh();
        }
        // «Запустить через VPN» / «Терминал через VPN» start programs as the person, not as the administrator this app runs as, with the tunnel's proxy variables: proven on the real session here
        try
        {
            var cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            Kvn.Core.UnelevatedLauncher.Start(cmd, $"/c set HTTPS_PROXY>\"{Path.Combine(dir, "launch-env.txt")}\" & whoami /groups > \"{Path.Combine(dir, "launch-groups.txt")}\"", Kvn.Services.EnvProxyPlan.ForChild("127.0.0.1", 2080));
            await Task.Delay(2500);
        }
        catch (System.ComponentModel.Win32Exception e) { File.WriteAllText(Path.Combine(dir, "launch-error.txt"), e.Message); }
        File.WriteAllText(Path.Combine(dir, "done"), "ok"); _exiting = true; _vm.Shutdown(); _tray.Dispose(); EndProcess();
    }
    static T? FindPage<T>(DependencyObject? o) where T : class
    {
        if (o is null) return null; if (o is T t) return t;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) if (FindPage<T>(VisualTreeHelper.GetChild(o, i)) is { } r) return r;
        return null;
    }
    static ScrollViewer? FindScroll(DependencyObject? o)
    {
        if (o is null) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if (c is ScrollViewer sv && sv.ScrollableHeight > 1) return sv; if (FindScroll(c) is { } r) return r; }
        return null;
    }
    /// Screenshot runs: scroll the page that is open to its end (what is under the fold is also part of the picture).
    async Task ScrollPageToEnd()
    {
        ScrollViewer? Find(DependencyObject o) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if (c is ScrollViewer sv && sv.ScrollableHeight > 1) return sv; if (Find(c) is { } r) return r; } return null; }
        if (Host.Content is DependencyObject root && Find(root) is { } v) { v.ChangeView(null, v.ScrollableHeight, null, true); await Task.Delay(500); }
    }
    /// Screenshot runs: bring the line with this text into view (a row of a long page).
    /// Carries out `TrayClick.Decide` for a left click on the tray icon.
    void ToggleFromTray()
    {
        var presenter = AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter; bool minimized = presenter?.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized;
        switch (Kvn.Core.TrayClick.Decide(AppWindow.IsVisible, minimized))
        {
            case Kvn.Core.TrayClickAction.Hide: AppWindow.Hide(); break;
            case Kvn.Core.TrayClickAction.RestoreAndShow: presenter?.Restore(); AppWindow.Show(); Activate(); break;
            default: AppWindow.Show(); Activate(); break;
        }
    }

    /// The editor of the open page by its language, not the one built last: pages stay alive, and the menu check opens them in an order of its own.
    Kvn.Ui.Controls.CodeView EditorOf(string language) => Descendants<Kvn.Ui.Controls.CodeView>((DependencyObject)Host.Content).FirstOrDefault(c => c.LanguageName == language) ?? throw new InvalidOperationException($"no «{language}» editor on the open page");
    static IEnumerable<T> Descendants<T>(DependencyObject o) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if (c is T t) yield return t; foreach (var d in Descendants<T>(c)) yield return d; }
    }
    async Task ShowTextOnPage(string text)
    {
        TextBlock? Find(DependencyObject o) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); if (c is TextBlock tb && tb.Text == text) return tb; if (Find(c) is { } r) return r; } return null; }
        if (Host.Content is DependencyObject root && Find(root) is { } t) { t.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.35, AnimationDesired = false }); await Task.Delay(600); }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ClientToScreen(nint h, ref PointInt32 p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint WindowFromPoint(PointInt32 p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint GetAncestor(nint h, uint kind);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetClassNameW(nint h, char[] name, int size);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(uint flags, int x, int y, uint data, nuint extra);
    /// The menu itself: every page of `Nav` must be an item of it (1.0.2 went out with thirteen pages missing), every section unfolded, and the folded menu with the list of a section open and a choice made.
    async Task ShootMenu(string dir, string theme)
    {
        var pages = Kvn.Ui.Nav.Items.SelectMany(n => n.Tabs is null ? new[] { n.Key } : n.Tabs.Select(t => n.Key + "/" + t.Key)).ToList(); var menu = Kvn.Ui.Nav.Menu.Select(x => x.Path).ToList();
        if (pages.Except(menu).Concat(menu.Except(pages)).ToList() is { Count: > 0 } wrong) throw new InvalidOperationException("the side menu and the pages differ: " + string.Join(", ", wrong));
        var log = new List<string>(); bool open = MenuPane.IsPaneOpen; MenuPane.IsPaneOpen = true; await Task.Delay(700); await Shot("start");
        string Now() => _key + (CurrentTab(_key) is { } t ? "/" + t : "");
        Task Shot(string name) => Save(Path.Combine(dir, $"{theme}-nav-{name}.png"));
        double TopOf(string path) => MenuPane.Row(path)!.TransformToVisual(Root).TransformPoint(new Point(0, 0)).Y; var stand = menu.ToDictionary(x => x, TopOf);
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea; log.Add($"screen {area.Width}x{area.Height}, window {AppWindow.Size.Width}x{AppWindow.Size.Height} at {AppWindow.Position.X},{AppWindow.Position.Y}");
        string hit = ""; var top = AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter; if (top is not null) top.IsAlwaysOnTop = true;   // another program of the test machine must not take the clicks
        // every line is clicked with the real mouse; a choice set from code hides lost clicks
        async Task Click(FrameworkElement it)
        {
            // a small screen cuts the lower lines of the window off, and the mouse cannot go there: the window is moved up until the line is on the screen
            int y = (int)(it.TransformToVisual(null).TransformPoint(new Point(0, 0)).Y * Root.XamlRoot.RasterizationScale); AppWindow.Move(new PointInt32(area.X, area.Y + Math.Min(0, area.Height / 2 - y))); await Task.Delay(80);
            var at = it.TransformToVisual(null).TransformPoint(new Point(Math.Min(60, it.ActualWidth / 2), it.ActualHeight / 2)); double k = Root.XamlRoot.RasterizationScale; var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this); var p = new PointInt32(0, 0);
            SetForegroundWindow(hwnd); ClientToScreen(hwnd, ref p); p.X += (int)(at.X * k); p.Y += (int)(at.Y * k); SetCursorPos(p.X, p.Y); await Task.Delay(120); var over = GetAncestor(WindowFromPoint(p), 2); hit = ""; if (over != hwnd) { var cls = new char[128]; int n = GetClassNameW(over, cls, 128); hit = ", ANOTHER WINDOW under the pointer: " + new string(cls, 0, n); }
            mouse_event(2, 0, 0, 0, 0); await Task.Delay(60); mouse_event(4, 0, 0, 0, 0); await Task.Delay(700);
        }
        void Check(string how, string path) { var moved = menu.Where(x => Math.Abs(TopOf(x) - stand[x]) > 0.5).ToList(); bool ok = Now() == path && MenuPane.Marked == path && moved.Count == 0; log.Add($"{(ok ? "ok  " : "BAD ")} {how} {path} -> {Now()}, mark {MenuPane.Marked}, moved lines {moved.Count}{hit}"); }
        int rounds = int.TryParse(Environment.GetEnvironmentVariable("KVN_SHOT_MENU"), out var r) ? r : 1;   // a click that is lost only sometimes needs more than one round
        for (int round = 0; round < rounds; round++) foreach (var path in menu) { await Click(MenuPane.Row(path)!); Check("open", path); if (round == 0 && path is "servers/subs" or "routing/bypass" or "settings/aboutus") await Shot("in-" + path.Replace('/', '-')); }
        double bottom = TopOf(menu[^1]) + MenuPane.Row(menu[^1])!.ActualHeight; log.Add($"{(bottom <= Root.ActualHeight ? "ok  " : "BAD ")} the menu ends at {bottom:0} of {Root.ActualHeight:0}");
        await Click(MenuBtn); log.Add($"{(!MenuPane.IsPaneOpen ? "ok  " : "BAD ")} the button folds the menu"); foreach (var path in menu) { await Click(MenuPane.Row(path)!); Check("folded", path); if (path == "servers/subs") await Shot("folded"); }
        await Click(MenuBtn); log.Add($"{(MenuPane.IsPaneOpen ? "ok  " : "BAD ")} the button unfolds the menu"); Check("unfolded", menu[^1]);
        // a low window: the lines get denser, then the menu scrolls, and the open page's line is in sight
        var size = AppWindow.Size; AppWindow.Resize(new SizeInt32(size.Width, (int)(560 * Root.XamlRoot.RasterizationScale))); await Task.Delay(700); Open("dashboard"); await Task.Delay(500); Open("settings/about"); await Task.Delay(900); double low = TopOf("settings/about"); log.Add($"{(low > 40 && low < Root.ActualHeight - 20 ? "ok  " : "BAD ")} low window: the open line stands at {low:0} of {Root.ActualHeight:0}"); await Shot("low");
        AppWindow.Resize(size); await Task.Delay(700); File.WriteAllLines(Path.Combine(dir, "menu.log"), log); MenuPane.IsPaneOpen = open; Open("dashboard"); if (top is not null) top.IsAlwaysOnTop = false; await Task.Delay(900);
        if (log.Any(l => l.StartsWith("BAD"))) File.WriteAllLines(Path.Combine(dir, "MENU-FAILED.txt"), log);
    }
    /// The question on the screen: a dialog lives in the popup layer, which a picture of the window does not have.
    async Task SaveDialogForShot(string path)
    {
        var dialog = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Select(p => p.Child).OfType<ContentDialog>().FirstOrDefault(); if (dialog is null) { File.WriteAllText(path + ".err", "no dialog"); return; }
        await Save(path, dialog); dialog.Hide(); await Task.Delay(400);
    }
    async Task Save(string path, UIElement? what = null)
    {
        try
        {
            var rtb = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap(); await rtb.RenderAsync(what ?? Root); var px = await rtb.GetPixelsAsync();
            using var ms = new InMemoryRandomAccessStream(); var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ms);
            enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)rtb.PixelWidth, (uint)rtb.PixelHeight, 96, 96, px.ToArray()); await enc.FlushAsync();
            ms.Seek(0); using var fs = File.Create(path); await ms.AsStreamForRead().CopyToAsync(fs);
        }
        catch (Exception e) { File.WriteAllText(path + ".err", e.ToString()); }
    }

    sealed class Dlg : IDialogs
    {
        readonly MainWindow _w; public Dlg(MainWindow w) { _w = w; }
        public Task<bool> Confirm(string title, string text, string ok) => Show(title, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 380 }, ok);
        public Task<bool> Confirm(string title, string text, string ok, string other) => Show(title, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 380 }, ok, other);
        public Task<bool> Edit(string title, object vm, string ok) => _w.ShowPage(title, DialogContent.For(vm), string.IsNullOrEmpty(ok) ? null : ok, string.IsNullOrEmpty(ok) ? "Закрыть" : "Отмена", null, vm is IClosable c ? close => c.RequestClose = close : null);
        /// The big read-only window: fills most of the app window, sections with rows (selectable text), the primary button copies `CopyText` and keeps the window open.
        public async Task Details(DetailsVM vm)
        {
            var panel = new StackPanel { Spacing = 20 };
            foreach (var g in vm.Groups)
            {
                var section = new StackPanel { Spacing = 8 }; section.Children.Add(new TextBlock { Text = g.Title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                var grid = new Grid { ColumnSpacing = 24, RowSpacing = 8 }; grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                int row = 0; foreach (var kv in g.Rows) { grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); var k = new TextBlock { Text = kv.Key, Opacity = 0.65, TextWrapping = TextWrapping.Wrap }; var v = new TextBlock { Text = kv.Value.Length == 0 ? "—" : kv.Value, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap }; Grid.SetRow(k, row); Grid.SetRow(v, row); Grid.SetColumn(v, 1); grid.Children.Add(k); grid.Children.Add(v); row++; }
                section.Children.Add(new Border { Style = (Style)Application.Current.Resources["Card"], Padding = new Thickness(16, 12, 16, 12), Child = grid }); /* the same plate as every other card (visible in the light theme too) */ panel.Children.Add(section);
            }
            Action? copy = null;
            if (vm.CopyLabel.Length > 0 && vm.CopyText.Length > 0) copy = () => { var data = new Windows.ApplicationModel.DataTransfer.DataPackage(); data.SetText(vm.CopyText); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data); _w._vm.ShowToast("Скопировано"); };
            await _w.ShowPage(vm.Title, new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Tag = "wide" }, copy is null ? null : vm.CopyLabel, "Закрыть", copy is null ? null : () => { copy(); return false; });   // the copy button keeps the page open
        }
        async Task<bool> Show(string title, object content, string ok, string other = "Отмена")
        {
            var d = new ContentDialog { XamlRoot = _w.Root.XamlRoot, Title = title, Content = content, PrimaryButtonText = ok, CloseButtonText = other, DefaultButton = other == "Отмена" ? ContentDialogButton.Primary : ContentDialogButton.Close /* the careful answer is the bright one */, RequestedTheme = _w.Root.ActualTheme };
            return await d.ShowAsync() == ContentDialogResult.Primary;
        }
    }
}
