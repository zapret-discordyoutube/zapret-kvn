using System.Runtime.InteropServices;
using Kvn.Core;
using Microsoft.UI; using Microsoft.UI.Windowing; using Microsoft.UI.Xaml; using Microsoft.UI.Xaml.Controls; using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
namespace Kvn.Ui;

/// The popup of the notification-area icon: the app's own small window (acrylic, borderless, closes when it loses focus) instead of the old system menu.
/// It only shows the state and runs the same commands as the main window: connect or disconnect, the favourite servers, the mode, Zapret, the proxy address, open, update, exit.
public sealed class TrayMenuWindow : Window
{
    const double WidthDip = 308;
    readonly MainVM _vm; readonly Action _open, _exit; readonly StackPanel _list = new() { Spacing = 2, Margin = new Thickness(8) };
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);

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

    public void Hide() { try { AppWindow.Hide(); } catch (Exception) { } }

    /// Show the menu next to the icon: above the point when the taskbar is at the bottom, below it otherwise, always inside the screen.
    public void ShowAt(System.Drawing.Point cursor)
    {
        Build();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this); double scale = Math.Max(96, GetDpiForWindow(hwnd)) / 96.0;
        _list.Measure(new Windows.Foundation.Size(WidthDip, double.PositiveInfinity)); int w = (int)(WidthDip * scale), h = (int)((_list.DesiredSize.Height + 16) * scale);
        var work = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Nearest).WorkArea;
        int x = Math.Clamp(cursor.X - w / 2, work.X + 8, Math.Max(work.X + 8, work.X + work.Width - w - 8));
        int y = cursor.Y - h - 10 >= work.Y ? cursor.Y - h - 10 : Math.Min(cursor.Y + 10, work.Y + work.Height - h - 8);
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h)); AppWindow.Show(); Activate(); SetForegroundWindow(hwnd);
        // The first measure above is only a guess (the buttons have no template before they are shown): once the real layout exists, fit the window to it, keeping it inside the screen.
        void Fit(object? _, object __)
        {
            _list.LayoutUpdated -= Fit; if (_list.ActualHeight < 10) return;
            int real = (int)((_list.ActualHeight + 16) * scale); if (Math.Abs(real - h) < 3) return;
            int top = cursor.Y - real - 10 >= work.Y ? cursor.Y - real - 10 : Math.Min(cursor.Y + 10, work.Y + work.Height - real - 8);
            AppWindow.MoveAndResize(new RectInt32(x, Math.Max(work.Y, top), w, Math.Min(real, work.Height)));
        }
        _list.LayoutUpdated += Fit;
    }

    void Build()
    {
        _list.Children.Clear(); var on = _vm.State == ConnState.On; var busy = _vm.State is ConnState.Connecting or ConnState.Stopping;
        // header: a dot in the colour of the state, the title and the server line
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center, Fill = new SolidColorBrush(on ? Windows.UI.Color.FromArgb(255, 46, 194, 126) : busy ? Windows.UI.Color.FromArgb(255, 245, 166, 35) : Windows.UI.Color.FromArgb(255, 142, 142, 147)) };
        var head = new Grid { Margin = new Thickness(10, 8, 10, 6), ColumnSpacing = 10 }; head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); head.ColumnDefinitions.Add(new ColumnDefinition());
        head.Children.Add(dot); var texts = new StackPanel(); Grid.SetColumn(texts, 1);
        texts.Children.Add(new TextBlock { Text = _vm.TrayTitle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15 });
        texts.Children.Add(new TextBlock { Text = _vm.TraySub, Opacity = 0.7, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis }); head.Children.Add(texts); _list.Children.Add(head);
        // the main action
        var main = Row(on || busy ? "" : "", on ? "Отключиться" : busy ? "Отменить подключение" : "Подключиться", null, () => _vm.ConnectCmd.Execute(null), accent: !on && !busy); _list.Children.Add(main);
        // the favourite and the current servers: a click switches to that server
        var top = _vm.Top.Take(5).ToList();
        if (top.Count > 0) { _list.Children.Add(Label("Серверы")); foreach (var s in top) { var item = s; _list.Children.Add(Row(item.IsCurrent ? "" : "", item.Name, item.PingText is { Length: > 0 } p && item.Ping > 0 ? p : null, () => _vm.ConnectToCmd.Execute(item))); } }
        // the mode: system proxy or TUN (applies at the next connection)
        _list.Children.Add(Label("Режим")); var modes = new Grid { ColumnSpacing = 6, Margin = new Thickness(2, 0, 2, 0) }; modes.ColumnDefinitions.Add(new ColumnDefinition()); modes.ColumnDefinitions.Add(new ColumnDefinition());
        var m1 = Mode("Прокси", !_vm.Cfg.Tun, () => _vm.SetProxyModeCmd.Execute(null)); var m2 = Mode("TUN", _vm.Cfg.Tun, () => _vm.SetTunModeCmd.Execute(null)); Grid.SetColumn(m2, 1); modes.Children.Add(m1); modes.Children.Add(m2); _list.Children.Add(modes);
        // Zapret
        _list.Children.Add(Label("Zapret")); _list.Children.Add(Row("", _vm.Zapret.ToggleText + " Zapret", _vm.Zapret.PresetName, () => _vm.Zapret.ToggleCmd.Execute(null)));
        if (!_vm.Cfg.Tun) _list.Children.Add(Row("", "Скопировать прокси", _vm.ProxyHttpText, () => _vm.CopyHttpCmd.Execute(null)));
        _list.Children.Add(new Border { Height = 1, Opacity = 0.15, Background = new SolidColorBrush(Colors.Gray), Margin = new Thickness(6, 4, 6, 4) });
        _list.Children.Add(Row("", "Открыть окно", null, _open));
        _list.Children.Add(Row("", "Проверить обновления", null, () => { _open(); _vm.Updates.CheckCmd.Execute(null); }));
        _list.Children.Add(Row("", "Выход", null, _exit));
    }

    static TextBlock Label(string text) => new() { Text = text, Opacity = 0.6, FontSize = 11, Margin = new Thickness(10, 8, 0, 2) };

    Button Row(string glyph, string title, string? sub, Action click, bool accent = false)
    {
        var g = new Grid { ColumnSpacing = 10, MinHeight = 32 }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) }); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        var t = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = accent ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal }; Grid.SetColumn(t, 1); g.Children.Add(t);
        if (sub is { Length: > 0 }) { var s = new TextBlock { Text = sub, Opacity = 0.65, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 130, TextTrimming = TextTrimming.CharacterEllipsis }; Grid.SetColumn(s, 2); g.Children.Add(s); }
        var b = new Button { Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(0), Background = accent ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : new SolidColorBrush(Colors.Transparent) };
        if (accent) { b.Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"]; }
        b.Click += (_, _) => { Hide(); click(); }; return b;
    }

    Button Mode(string text, bool chosen, Action click)
    {
        var b = new Button { Content = new TextBlock { Text = text, HorizontalAlignment = HorizontalAlignment.Center }, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(0) };
        b.Background = chosen ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : new SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 128));
        if (chosen) b.Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"];
        b.Click += (_, _) => { Hide(); click(); }; return b;
    }
}
