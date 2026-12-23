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
    /// Owner 2026-12-21 «открывается так будто питон»: the page came in from full transparency over 340 ms (and the old one faded 220 ms), so even a page built in 10 ms was only seen a third of a second later.
    /// Now the new page is there at once, fully opaque, and only moves a short way into place; the old one leaves at once.
    public const int InMs = 120, OutMs = 0;
    FrameworkElement? _current; int _generation;

    /// Pages kept in the tree while hidden (owner 2026-12-03: «the Servers page lags slightly every time it opens»). A page that leaves the tree unloads its list, and the next open realized and bound every row again (117-225 ms
    /// with 2344 servers on win10); a kept page is only collapsed, so showing it again is one layout pass. Only pages that do no work on Loaded/Unloaded may be kept (the dashboard scene, the editor caret, the sharing timer do).
    static readonly HashSet<FrameworkElement> Kept = new(ReferenceEqualityComparer.Instance);
    public static void Keep(FrameworkElement page) => Kept.Add(page);

    /// A page built ahead (PageCache.WarmUp): it joins the host unseen, takes part in the window's own next layout pass and is collapsed after it, so its first open is a return.
    /// Never `UpdateLayout()` here (until 1.0.3): a layout forced from inside a queue item, over a page that is sliding in or animating, is work the framework does not expect at that moment, and an error in it ends the program.
    public void Prepare(FrameworkElement page)
    {
        if (Children.Contains(page) || ReferenceEquals(page, _current)) return;
        page.Opacity = 0; page.IsHitTestVisible = false; Children.Insert(0, page);
        void Settled(object? s, object e)
        {
            page.LayoutUpdated -= Settled;
            DispatcherQueue.Post(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { page.IsHitTestVisible = true; page.Opacity = 1; if (!ReferenceEquals(page, _current) && Children.Contains(page)) page.Visibility = Visibility.Collapsed; });
        }
        page.LayoutUpdated += Settled;
    }

    void Show(FrameworkElement page) { Reset(page); page.Visibility = Visibility.Visible; if (!Children.Contains(page)) Children.Add(page); }
    void Leave(FrameworkElement gone) { Reset(gone); if (Kept.Contains(gone)) gone.Visibility = Visibility.Collapsed; else Children.Remove(gone); PagesMoved(); }
    /// What moves without an end goes by what can be seen: asked now and once more when the new page is laid out (Anim.PagesChanged).
    void PagesMoved() { Anim.PagesChanged(); DispatcherQueue.Post(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Anim.PagesChanged); }

    public SlideHost() { SizeChanged += (_, e) => Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) }; HorizontalAlignment = HorizontalAlignment.Stretch; VerticalAlignment = VerticalAlignment.Stretch; }

    /// What is shown now. Setting it swaps at once, with no animation (first page, screenshots, overlays that replace the page).
    public FrameworkElement? Content
    {
        get => _current;
        set { Finish(); Children.Clear(); _current = value; if (value is not null) Show(value); PagesMoved(); }   // a hard swap (first page, screenshots, overlays that move the page elsewhere) lets go of the kept pages too
    }

    /// `direction` < 0: the new page comes from the left; > 0: from the right; 0: no move, only the swap.
    public void SlideTo(FrameworkElement next, int direction)
    {
        if (ReferenceEquals(next, _current)) return;
        var old = _current; if (old is null || direction == 0 || ActualWidth < 200) { Content = next; return; }
        Finish(); int generation = ++_generation; double distance = 24 * Math.Sign(direction);
        Show(next); _current = next; Leave(old);
        var enter = new TranslateTransform { X = distance }; next.RenderTransform = enter; next.Opacity = 1;
        Anim.Run(enter, "X", distance, 0, InMs);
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
