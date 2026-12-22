using System.Runtime.InteropServices;
using Kvn.Core;
using Microsoft.UI; using Microsoft.UI.Windowing; using Microsoft.UI.Xaml; using Microsoft.UI.Xaml.Controls; using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
namespace Kvn.Ui;

/// The popup of the notification-area icon: the app's own small window (acrylic, borderless, closes when it loses focus) instead of the old system menu.
/// It only shows the state and runs the same commands as the main window: connect or disconnect, the favourite servers, the mode, Zapret, the proxy address, open, update, exit.
public sealed class TrayMenuWindow : Window
{
    const double WidthDip = 296;
    readonly MainVM _vm; readonly Action _open, _exit; readonly StackPanel _list = new() { Spacing = 6, Margin = new Thickness(8) };
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(NativePoint p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint what);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public TrayMenuWindow(MainVM vm, Action open, Action exit)
    {
        _vm = vm; _open = open; _exit = exit;
        var presenter = OverlappedPresenter.CreateForContextMenu(); AppWindow.SetPresenter(presenter);
        try { ExtendsContentIntoTitleBar = true; SystemBackdrop = new DesktopAcrylicBackdrop(); } catch (Exception) { }
        Content = new Border { Child = _list, CornerRadius = new CornerRadius(8) };
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) Hide(); };
    }

    /// Screenshot runs only: shows the popup and renders ITS content to a PNG inside the app (a window capture of WinUI comes out blank on the test machine).
    public async Task ShotAsync(string path, System.Drawing.Point at)
    {
        try
        {
            ShowAt(at); if (Content is Border back) back.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 44, 44, 44)); await Task.Delay(700);   // the acrylic is not part of a render: a plain dark backdrop for the picture only
            var rtb = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap(); await rtb.RenderAsync((FrameworkElement)Content); var px = await rtb.GetPixelsAsync();
            using var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream(); var enc = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, ms);
            enc.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, (uint)rtb.PixelWidth, (uint)rtb.PixelHeight, 96, 96, System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(px)); await enc.FlushAsync();
            ms.Seek(0); using var fs = File.Create(path); await System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(ms).CopyToAsync(fs);
        }
        catch (Exception e) { File.WriteAllText(path + ".err", e.ToString()); }
        Hide();
    }

    /// Screenshot runs only: where the menu lands for a click at `cursor`, and whether it is wholly inside the work area (the screen without the taskbar).
    public async Task<string> PlacementAsync(System.Drawing.Point cursor)
    {
        ShowAt(cursor); await Task.Delay(500); var r = AppWindow.Position; var sz = AppWindow.Size; var work = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest).WorkArea; Hide();
        bool inside = r.X >= work.X && r.Y >= work.Y && r.X + sz.Width <= work.X + work.Width && r.Y + sz.Height <= work.Y + work.Height;
        return $"click at {cursor.X},{cursor.Y}: window {r.X},{r.Y} {sz.Width}x{sz.Height}, work area {work.X},{work.Y} {work.Width}x{work.Height}: inside={inside}";
    }

    public void Hide() { try { AppWindow.Hide(); } catch (Exception) { } }

    /// The window that holds the icon: the panel of hidden icons or the taskbar. Asked by the point and not by a class name (the panel is another window on Windows 10 and on 11); our own windows do not count.
    static PopupPlacement.Box? HolderAt(System.Drawing.Point p, PopupPlacement.Box work)
    {
        try
        {
            var top = GetAncestor(WindowFromPoint(new NativePoint { X = p.X, Y = p.Y }), 2 /* GA_ROOT */); if (top == IntPtr.Zero) return null;
            GetWindowThreadProcessId(top, out var pid); if (pid == Environment.ProcessId || !GetWindowRect(top, out var r)) return null;
            var box = new PopupPlacement.Box(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top); bool topmost = (GetWindowLongPtr(top, -20 /* GWL_EXSTYLE */).ToInt64() & 8 /* WS_EX_TOPMOST */) != 0;
            return PopupPlacement.IsHolder(box, work, topmost) ? box : null;
        }
        catch (Exception) { return null; }
    }

    /// Show the menu next to the icon, always inside the screen and beside the panel of hidden icons, never under it: PopupPlacement decides.
    public void ShowAt(System.Drawing.Point cursor)
    {
        Build();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this); double scale = Math.Max(96, GetDpiForWindow(hwnd)) / 96.0;
        _list.Measure(new Windows.Foundation.Size(WidthDip, double.PositiveInfinity)); int w = (int)(WidthDip * scale), h = (int)((_list.DesiredSize.Height + 16) * scale);
        var work = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest).WorkArea;
        // The work area is the screen WITHOUT the taskbar: the menu is always placed inside it, so it can never slide under the taskbar (the icon is IN the taskbar, so «above the cursor» alone put the bottom edge behind it).
        var area = new PopupPlacement.Box(work.X, work.Y, work.Width, work.Height); var holder = HolderAt(cursor, area);   // asked before the menu is shown: afterwards the menu itself may be under the point
        (int X, int Y) Where(int height) => PopupPlacement.Where(cursor.X, cursor.Y, w, Math.Min(height, work.Height - 16), area, holder);
        var (x, y) = Where(h);
        AppWindow.MoveAndResize(new RectInt32(x, y, w, Math.Min(h, work.Height - 16))); AppWindow.Show(); Activate(); SetForegroundWindow(hwnd);
        SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 1 | 2 | 16 /* keep the size and the place, do not activate */);   // for a screen with no free side: then at least over the panel
        // The first measure above is only a guess (the buttons have no template before they are shown): once the real layout exists, fit the window to it, keeping it inside the screen.
        void Fit(object? _, object __)
        {
            _list.LayoutUpdated -= Fit; if (_list.ActualHeight < 10) return;
            int real = (int)((_list.ActualHeight + 16) * scale); if (Math.Abs(real - h) < 3) return;
            var (fx, fy) = Where(real);
            AppWindow.MoveAndResize(new RectInt32(fx, fy, w, Math.Min(real, work.Height - 16)));
        }
        _list.LayoutUpdated += Fit;
    }

    // ---- the look: a header with a round power button, one row for the mode, two tiles (Zapret, the proxy address), the favourite servers as small rows, and a footer of three small buttons ----
    static Windows.UI.Color C(byte r, byte g, byte b, byte a = 255) => Windows.UI.Color.FromArgb(a, r, g, b);
    static readonly Windows.UI.Color Green = C(46, 194, 126), Amber = C(245, 166, 35), Red = C(229, 72, 77);
    static Brush Res(string key) => (Brush)Application.Current.Resources[key];
    static Brush Tint(byte alpha = 34) => new SolidColorBrush(C(128, 128, 128, alpha));

    void Build()
    {
        _list.Children.Clear(); _list.Spacing = 6; var on = _vm.State == ConnState.On; var busy = _vm.State is ConnState.Connecting or ConnState.Stopping; var silent = _vm.StateKey == "silent"; var stateColor = silent ? Red : on ? Green : busy ? Amber : C(142, 142, 147);
        // header: the flag (or a shield) in a ring of the state's colour, the state and the server, and the round power button
        var head = new Grid { Margin = new Thickness(6, 4, 4, 2), ColumnSpacing = 10 }; head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); head.ColumnDefinitions.Add(new ColumnDefinition()); head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ring = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(stateColor), Background = Tint(26), VerticalAlignment = VerticalAlignment.Center };
        var flag = on || busy ? Kvn.Ui.FlagImageConverter.For(_vm.CurrentCountry) : null;
        ring.Child = flag != null ? new Border { Margin = new Thickness(3), CornerRadius = new CornerRadius(16), Child = new Image { Source = flag, Stretch = Stretch.UniformToFill } } : new FontIcon { Glyph = "\uE72E", FontSize = 16, Foreground = new SolidColorBrush(stateColor), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(ring); var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 }; Grid.SetColumn(texts, 1);
        texts.Children.Add(new TextBlock { Text = _vm.TrayTitle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15 });
        texts.Children.Add(new TextBlock { Text = _vm.TraySub, Opacity = 0.7, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis }); head.Children.Add(texts);
        var power = new Button { Width = 38, Height = 38, Padding = new Thickness(0), CornerRadius = new CornerRadius(19), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center, Content = new FontIcon { Glyph = busy ? "\uE711" : "\uE7E8", FontSize = 17 } };
        power.Background = on || busy ? new SolidColorBrush(Windows.UI.Color.FromArgb(46, stateColor.R, stateColor.G, stateColor.B)) : Res("AccentFillColorDefaultBrush"); power.Foreground = on || busy ? new SolidColorBrush(stateColor) : Res("TextOnAccentFillColorPrimaryBrush");
        ToolTipService.SetToolTip(power, on ? "Отключиться" : busy ? "Отменить подключение" : "Подключиться"); Grid.SetColumn(power, 2); power.Click += (_, _) => { Hide(); _vm.ConnectCmd.Execute(null); }; head.Children.Add(power); _list.Children.Add(head);
        // the mode: one row, a label and a small segmented switch (applies at the next connection)
        var modeRow = new Grid { Margin = new Thickness(6, 2, 4, 0), ColumnSpacing = 8 }; modeRow.ColumnDefinitions.Add(new ColumnDefinition()); modeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        modeRow.Children.Add(new TextBlock { Text = "Режим", Opacity = 0.65, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var seg = new Border { Background = Tint(30), CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 } }; Grid.SetColumn(seg, 1);
        ((StackPanel)seg.Child).Children.Add(Mode("Прокси", !_vm.Cfg.Tun, () => _vm.SetProxyModeCmd.Execute(null))); ((StackPanel)seg.Child).Children.Add(Mode("TUN", _vm.Cfg.Tun, () => _vm.SetTunModeCmd.Execute(null)));
        modeRow.Children.Add(seg); _list.Children.Add(modeRow);
        // two tiles: Zapret (a click switches it) and the proxy address (a click copies it; not shown in the TUN mode, where there is no local proxy to hand out)
        var tiles = new Grid { ColumnSpacing = 6 }; tiles.ColumnDefinitions.Add(new ColumnDefinition()); if (!_vm.Cfg.Tun) tiles.ColumnDefinitions.Add(new ColumnDefinition());
        bool zOn = _vm.Zapret.SitesOn; var zt = Tile("\uE72E", "Zapret", zOn ? "работает" : "выключен", zOn, () => _vm.Zapret.ToggleCmd.Execute(null), "Пресет: " + _vm.Zapret.PresetName + (zOn ? ". Нажмите, чтобы остановить" : ". Нажмите, чтобы запустить")); tiles.Children.Add(zt);
        if (!_vm.Cfg.Tun) { var pt = Tile("\uE8C8", "Прокси", _vm.ProxyHttpText, false, () => _vm.CopyHttpCmd.Execute(null), "Скопировать адрес HTTP-прокси"); Grid.SetColumn(pt, 1); tiles.Children.Add(pt); }
        _list.Children.Add(tiles);
        // the favourite and the current servers: small rows, a click switches to that server
        var top = _vm.Top.Take(4).ToList();
        if (top.Count > 0)
        {
            _list.Children.Add(new TextBlock { Text = "Серверы", Opacity = 0.6, FontSize = 11, Margin = new Thickness(6, 4, 0, 0) });
            foreach (var item in top) _list.Children.Add(ServerRowOf(item));
        }
        // the footer: three small buttons
        _list.Children.Add(new Border { Height = 1, Opacity = 0.15, Background = new SolidColorBrush(Colors.Gray), Margin = new Thickness(4, 2, 4, 0) });
        var foot = new Grid { ColumnSpacing = 4 }; for (int i = 0; i < 3; i++) foot.ColumnDefinitions.Add(new ColumnDefinition());
        var b1 = FootButton("\uE8A7", "Окно", "Открыть окно программы", _open); var b2 = FootButton("\uE895", "Обновить", "Проверить обновления", () => { _open(); _vm.Updates.CheckCmd.Execute(null); }); var b3 = FootButton("\uE7E8", "Выход", "Выйти из программы", _exit, danger: true);
        Grid.SetColumn(b2, 1); Grid.SetColumn(b3, 2); foot.Children.Add(b1); foot.Children.Add(b2); foot.Children.Add(b3); _list.Children.Add(foot);
    }

    Button Tile(string glyph, string title, string sub, bool active, Action click, string tip)
    {
        var inner = new Grid { ColumnSpacing = 8 }; inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); inner.ColumnDefinitions.Add(new ColumnDefinition());
        var tileIcon = new FontIcon { Glyph = glyph, FontSize = 15, VerticalAlignment = VerticalAlignment.Center }; if (active) tileIcon.Foreground = new SolidColorBrush(Green); inner.Children.Add(tileIcon);   // never Foreground = null: that is a local value of «nothing» and the icon is not drawn
        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(t, 1);
        t.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        t.Children.Add(new TextBlock { Text = sub, FontSize = 11, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis }); inner.Children.Add(t);
        var b = new Button { Content = inner, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 7, 8, 7), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(active ? 1 : 0), BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(120, Green.R, Green.G, Green.B)) };
        b.Background = active ? new SolidColorBrush(Windows.UI.Color.FromArgb(28, Green.R, Green.G, Green.B)) : Tint(30); ToolTipService.SetToolTip(b, tip); b.Click += (_, _) => { Hide(); click(); }; return b;
    }

    Button ServerRowOf(ServerItem item)
    {
        var g = new Grid { ColumnSpacing = 8, Height = 24 }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) }); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fl = Kvn.Ui.FlagImageConverter.For(item.Country);
        if (fl != null) g.Children.Add(new Border { Width = 20, Height = 14, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center, Child = new Image { Source = fl, Stretch = Stretch.UniformToFill } });
        else g.Children.Add(new FontIcon { Glyph = "\uE774", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
        var name = new TextBlock { Text = item.Name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = item.IsCurrent ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal }; Grid.SetColumn(name, 1); g.Children.Add(name);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(right, 2);
        var dead = item.IsCurrent && _vm.StateKey == "silent";   // the last measured delay of a server that does not answer now would be a lie
        if (!dead && item.PingText is { Length: > 0 } p && item.Ping > 0) right.Children.Add(new TextBlock { Text = p, FontSize = 11, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center });
        if (item.IsCurrent) right.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(dead ? Red : Green), VerticalAlignment = VerticalAlignment.Center }); g.Children.Add(right);
        var b = new Button { Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 2, 8, 2), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent) };
        b.Click += (_, _) => { Hide(); _vm.ConnectToCmd.Execute(item); }; return b;
    }

    Button FootButton(string glyph, string text, string tip, Action click, bool danger = false)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        var icon = new FontIcon { Glyph = glyph, FontSize = 13 }; var label = new TextBlock { Text = text, FontSize = 12 };
        if (danger) { var red = new SolidColorBrush(C(232, 90, 90)); icon.Foreground = red; label.Foreground = red; }   // only a colour that exists: Foreground = null draws nothing
        sp.Children.Add(icon); sp.Children.Add(label);
        var b = new Button { Content = sp, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4, 6, 4, 6), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent) };
        ToolTipService.SetToolTip(b, tip); b.Click += (_, _) => { Hide(); click(); }; return b;
    }

    Button Mode(string text, bool chosen, Action click)
    {
        var b = new Button { Content = new TextBlock { Text = text, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center }, MinWidth = 64, Padding = new Thickness(10, 3, 10, 3), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(0) };
        b.Background = chosen ? Res("AccentFillColorDefaultBrush") : new SolidColorBrush(Colors.Transparent); if (chosen) b.Foreground = Res("TextOnAccentFillColorPrimaryBrush");
        b.Click += (_, _) => { Hide(); click(); }; return b;
    }
}
