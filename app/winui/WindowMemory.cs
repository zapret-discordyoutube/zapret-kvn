using Kvn.Ui;
using Kvn.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
namespace Spike;

/// What the window remembers between runs (owner 2026-11-30): its place, size and maximized state, whether the side menu is open and how wide it is (the person drags its right edge).
public sealed partial class MainWindow
{
    DispatcherQueueTimer? _saveTimer; NavGrip? _navGrip;

    /// Tells the view-model whether the window can be seen (shown and not minimized). Every change of the window is checked, because Windows reports a minimize as a move and a resize, not as a visibility change; setting the same value again does nothing.
    void InitWindowVisibility()
    {
        void Apply()
        {
            bool minimized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
            bool visible = Kvn.Core.AnimationPolicy.WindowVisible(AppWindow.IsVisible, minimized); _vm.WindowShown = AppWindow.IsVisible; _vm.SetWindowVisible(visible); Kvn.Ui.Anim.SetVisible(visible);
        }
        Apply(); AppWindow.Changed += (_, _) => Apply();
    }

    void InitWindowMemory(bool persist)
    {
        InitWindowVisibility();
        var cfg = _vm.Cfg;
        if (cfg.NavPaneWidth == WindowPlacement.NavOldDefault) cfg.NavPaneWidth = WindowPlacement.NavDefault;   // never dragged by the person: takes the narrower menu of 1.0.4
        MenuPane.OpenPaneLength = Math.Clamp(cfg.NavPaneWidth, WindowPlacement.NavMin, WindowPlacement.NavMax); MenuPane.IsPaneOpen = cfg.NavPaneOpen;
        if (persist) RestorePlacement(cfg);
        AddNavGrip(cfg);
        if (persist) _vm.Log("INFO", "окно", $"Меню: {(MenuPane.IsPaneOpen ? "открыто" : "закрыто")}, ширина {MenuPane.OpenPaneLength:0}; окно {AppWindow.Position.X},{AppWindow.Position.Y} {AppWindow.Size.Width}x{AppWindow.Size.Height}{(AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Maximized } ? ", развёрнуто" : "")} (восстановлено из настроек)");
        MenuPane.PaneToggled += () => { _navGrip!.Visibility = MenuPane.IsPaneOpen ? Visibility.Visible : Visibility.Collapsed; if (persist) cfg.NavPaneOpen = MenuPane.IsPaneOpen; };
        if (!persist) return;   // the screenshot runs and tests neither read nor write the person's window
        _saveTimer = DispatcherQueue.Timer(TimeSpan.FromMilliseconds(700), false, _ => SavePlacement());
        AppWindow.Changed += (_, e) => { if (e.DidSizeChange || e.DidPositionChange || e.DidPresenterChange) { _saveTimer!.Stop(); _saveTimer.Start(); } };
        AppWindow.Closing += (_, _) => SavePlacement();
    }

    void RestorePlacement(Settings cfg)
    {
        try
        {
            var all = DisplayArea.FindAll(); var areas = new List<DesktopRect>(); var main = DisplayArea.Primary.WorkArea;   // by index: LINQ over this WinRT list throws InvalidCastException
            DesktopRect Of(RectInt32 r) => new(r.X, r.Y, r.Width, r.Height);
            areas.Add(Of(main)); for (int i = 0; i < all.Count; i++) { var w = all[i].WorkArea; if (!(w.X == main.X && w.Y == main.Y)) areas.Add(Of(w)); }   // the main monitor first
            if (WindowPlacement.Fit(new DesktopRect(cfg.WinX, cfg.WinY, cfg.WinW, cfg.WinH), areas) is { } r) AppWindow.MoveAndResize(new RectInt32(r.X, r.Y, r.W, r.H));
            if (cfg.WinMaximized && AppWindow.Presenter is OverlappedPresenter p) p.Maximize();
        }
        catch (Exception) { }   // a place that cannot be restored must never stop the app from starting: it opens at the default one
    }

    /// Only a normal window is written: a maximized one keeps the size it had before (it comes back to it), a minimized one or one hidden in the tray has no meaningful place.
    void SavePlacement()
    {
        try
        {
            if (AppWindow.Presenter is not OverlappedPresenter p || !AppWindow.IsVisible) return; var cfg = _vm.Cfg;
            if (p.State == OverlappedPresenterState.Maximized) { cfg.WinMaximized = true; return; }
            if (p.State != OverlappedPresenterState.Restored) return;
            var pos = AppWindow.Position; var size = AppWindow.Size; cfg.WinMaximized = false;
            if (size.Width < 200 || size.Height < 200) return;
            cfg.WinX = pos.X; cfg.WinY = pos.Y; cfg.WinW = size.Width; cfg.WinH = size.Height;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    /// A thin handle on the right edge of the open side menu: drag it to widen or narrow the menu; the width is kept.
    void AddNavGrip(Settings cfg)
    {
        _navGrip = new NavGrip { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, Margin = new Thickness(MenuPane.OpenPaneLength - 4, 0, 0, 0), Visibility = MenuPane.IsPaneOpen ? Visibility.Visible : Visibility.Collapsed };
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(_navGrip, "Потяните, чтобы изменить ширину меню");
        Grid.SetRow(_navGrip, 1); Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(_navGrip, 50); bool drag = false;
        _navGrip.PointerPressed += (_, e) => { drag = true; _navGrip.CapturePointer(e.Pointer); e.Handled = true; };
        _navGrip.PointerMoved += (_, e) =>
        {
            if (!drag) return; double w = Math.Clamp(e.GetCurrentPoint(Root).Position.X, WindowPlacement.NavMin, WindowPlacement.NavMax);
            MenuPane.OpenPaneLength = w; _navGrip.Margin = new Thickness(w - 4, 0, 0, 0); e.Handled = true;
        };
        _navGrip.PointerReleased += (_, e) => { if (!drag) return; drag = false; _navGrip.ReleasePointerCapture(e.Pointer); cfg.NavPaneWidth = MenuPane.OpenPaneLength; e.Handled = true; };
        _navGrip.PointerCanceled += (_, _) => { drag = false; };
        Root.Children.Add(_navGrip);
    }
}

/// The handle of the side menu: a transparent strip that shows the left-right arrow over it.
sealed class NavGrip : Microsoft.UI.Xaml.Controls.Grid
{
    public NavGrip() { Width = 8; Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent); ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast); }
}
