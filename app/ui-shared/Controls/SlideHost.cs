#if !WPF
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Controls;

/// Holds one page and slides it out while the next slides in (the page transition of the shell and of the tab bars). Going to a later item moves the content to the left (the new page comes from the right), going to an earlier one moves it
/// to the right, so switching back and forth reads as a spatial move. Both pages are on screen for the length of the move, then the old one leaves the tree and its transform and opacity are reset so it can be shown again later.
/// Pages are cached instances, so the host never creates or disposes one. A switch during a move finishes the previous move at once (no stack of half-moved pages), and the same page again does nothing.
public sealed class SlideHost : Grid
{
    public const int InMs = 340, OutMs = 220;
    FrameworkElement? _current; int _generation;

    /// Pages kept in the tree while hidden (owner 2026-12-03: «the Servers page lags slightly every time it opens»). A page that leaves the tree unloads its list, and the next open realized and bound every row again (117-225 ms
    /// with 2344 servers on win10); a kept page is only collapsed, so showing it again is one layout pass. Only pages that do no work on Loaded/Unloaded may be kept (the dashboard scene, the editor caret, the sharing timer do).
    static readonly HashSet<FrameworkElement> Kept = new(ReferenceEqualityComparer.Instance);
    public static void Keep(FrameworkElement page) => Kept.Add(page);

    void Show(FrameworkElement page) { Reset(page); page.Visibility = Visibility.Visible; if (!Children.Contains(page)) Children.Add(page); }
    void Leave(FrameworkElement gone) { Reset(gone); if (Kept.Contains(gone)) gone.Visibility = Visibility.Collapsed; else Children.Remove(gone); }

    public SlideHost() { SizeChanged += (_, e) => Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) }; HorizontalAlignment = HorizontalAlignment.Stretch; VerticalAlignment = VerticalAlignment.Stretch; }

    /// What is shown now. Setting it swaps at once, with no animation (first page, screenshots, overlays that replace the page).
    public FrameworkElement? Content
    {
        get => _current;
        set { Finish(); Children.Clear(); _current = value; if (value is not null) Show(value); }   // a hard swap (first page, screenshots, overlays that move the page elsewhere) lets go of the kept pages too
    }

    /// `direction` < 0: the new page comes from the left; > 0: from the right; 0: no move, only the swap.
    public void SlideTo(FrameworkElement next, int direction)
    {
        if (ReferenceEquals(next, _current)) return;
        var old = _current; if (old is null || direction == 0 || ActualWidth < 200) { Content = next; return; }
        Finish(); int generation = ++_generation; double distance = Math.Min(96, Math.Max(40, ActualWidth * 0.08)) * Math.Sign(direction);
        Show(next); _current = next;
        var enter = new TranslateTransform { X = distance }; next.RenderTransform = enter; next.Opacity = 0;
        var leave = new TranslateTransform(); old.RenderTransform = leave;
        Anim.Run(enter, "X", distance, 0, InMs); Anim.Run(next, "Opacity", 0, 1, InMs);
        Anim.Run(leave, "X", 0, -distance, OutMs); Anim.Run(old, "Opacity", 1, 0, OutMs);
        _ = LeaveAfter(old, generation);
    }

    async Task LeaveAfter(FrameworkElement old, int generation)
    {
        await Task.Delay(Math.Max(InMs, OutMs) + 30);
        if (generation != _generation) return;   // a later switch has already finished this one
        Finish();
    }

    /// Ends a move in progress: only the current page stays, in its resting state.
    void Finish()
    {
        foreach (var gone in Children.OfType<FrameworkElement>().ToList()) if (!ReferenceEquals(gone, _current) && gone.Visibility == Visibility.Visible) Leave(gone);
        if (_current is not null) Reset(_current);
    }

    static void Reset(FrameworkElement e) { e.RenderTransform = null; e.Opacity = 1; }
}
#endif
