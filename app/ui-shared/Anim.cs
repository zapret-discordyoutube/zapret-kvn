using System.Collections.Concurrent;
#if WPF
using System.Windows; using System.Windows.Media; using System.Windows.Media.Animation; using System.Reflection;
#else
using Microsoft.UI.Xaml; using Microsoft.UI.Xaml.Media; using Microsoft.UI.Xaml.Media.Animation;
#endif
namespace Kvn.Ui;

/// One animation helper for both frameworks: same call, same easing, same timings.
public static class Anim
{
#if !WPF
    static readonly ConcurrentDictionary<(object, string), Storyboard> Running = new();
    static volatile bool _visible = true;
    /// A simple start (StartGuard): nothing moves, every animation is its last frame at once.
    public static bool Off;
    /// The window can be seen or not (`AnimationPolicy`): while it cannot, every running animation is paused (a looping spinner in a window in the tray would still cost a frame at the screen rate) and animations started meanwhile begin paused. Focus plays no part.
    public static void SetVisible(bool visible) { _visible = visible; foreach (var sb in Running.Values) { if (visible) sb.Resume(); else sb.Pause(); } }
#else
    public static void SetVisible(bool visible) { }
#endif
    public static void Run(DependencyObject o, string prop, double from, double to, int ms, int delay = 0, bool loop = false, bool reverse = false, bool ease = true)
    {
#if WPF
        var dp = (DependencyProperty)o.GetType().GetField(prop + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)!.GetValue(null)!;
        var a = new DoubleAnimation(from, to, new Duration(TimeSpan.FromMilliseconds(ms))) { BeginTime = TimeSpan.FromMilliseconds(delay), AutoReverse = reverse };
        if (ease) a.EasingFunction = new CubicEase { EasingMode = reverse ? EasingMode.EaseInOut : EasingMode.EaseOut };
        if (loop) a.RepeatBehavior = RepeatBehavior.Forever;
        ((IAnimatable)o).BeginAnimation(dp, a);
#else
        if (Running.TryRemove((o, prop), out var old)) old.Stop();
        if (Off) { o.GetType().GetProperty(prop)?.SetValue(o, loop || reverse ? from : to); return; }
        var a = new DoubleAnimation { From = from, To = to, Duration = new Duration(TimeSpan.FromMilliseconds(ms)), BeginTime = TimeSpan.FromMilliseconds(delay), AutoReverse = reverse, EnableDependentAnimation = !(prop is "Opacity" or "Angle" or "ScaleX" or "ScaleY" or "X" or "Y") };   // opacity and transforms animate on the compositor, not the UI thread
        if (ease) a.EasingFunction = new CubicEase { EasingMode = reverse ? EasingMode.EaseInOut : EasingMode.EaseOut };
        if (loop) a.RepeatBehavior = RepeatBehavior.Forever;
        Storyboard.SetTarget(a, o); Storyboard.SetTargetProperty(a, prop);
        var sb = new Storyboard(); sb.Children.Add(a); Running[(o, prop)] = sb; sb.Begin(); if (!_visible) sb.Pause();
#endif
    }
    public static void Stop(DependencyObject o, string prop, double reset)
    {
#if WPF
        var dp = (DependencyProperty)o.GetType().GetField(prop + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)!.GetValue(null)!;
        ((IAnimatable)o).BeginAnimation(dp, null); o.SetValue(dp, reset);
#else
        if (Running.TryRemove((o, prop), out var sb)) sb.Stop();
        o.GetType().GetProperty(prop)?.SetValue(o, reset);
#endif
    }
    /// Fade and slide a page or card in (staggered by delay).
    public static void SlideIn(FrameworkElement e, int delay = 0, double dy = 18, int ms = 360)
    {
        var tt = new TranslateTransform { Y = dy }; e.RenderTransform = tt; e.Opacity = 0;
        Run(e, "Opacity", 0, 1, ms, delay); Run(tt, "Y", dy, 0, ms + 60, delay);
    }
    /// One full turn of a picture (the logo): a rotation about its centre, slow at the end.
    public static void Spin(FrameworkElement e, int ms = 900)
    {
        if (e.RenderTransform is not RotateTransform rt) { rt = new RotateTransform(); e.RenderTransform = rt; }
        e.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5); Run(rt, "Angle", 0, 360, ms);
    }
    public static void Scale(FrameworkElement e, double to, int ms = 160)
    {
        if (e.RenderTransform is not ScaleTransform st) { st = new ScaleTransform { ScaleX = 1, ScaleY = 1 }; e.RenderTransform = st; }
        Run(st, "ScaleX", st.ScaleX, to, ms); Run(st, "ScaleY", st.ScaleY, to, ms);
    }
    /// Move a brush to a colour with its alpha (the status chip glows with a see-through tint, which `ColorTo` cannot say).
    public static void ColorToArgb(SolidColorBrush b, byte a, byte r, byte g, byte bl, int ms = 320)
    {
#if WPF
        b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(System.Windows.Media.Color.FromArgb(a, r, g, bl), new Duration(TimeSpan.FromMilliseconds(ms))));
#else
        var an = new ColorAnimation { To = Windows.UI.Color.FromArgb(a, r, g, bl), Duration = new Duration(TimeSpan.FromMilliseconds(ms)), EnableDependentAnimation = true, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(an, b); Storyboard.SetTargetProperty(an, "Color"); var sb = new Storyboard(); sb.Children.Add(an); sb.Begin();
#endif
    }
    public static void ColorTo(SolidColorBrush b, byte r, byte g, byte bl, int ms = 420)
    {
#if WPF
        b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(System.Windows.Media.Color.FromRgb(r, g, bl), new Duration(TimeSpan.FromMilliseconds(ms))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
#else
        var a = new ColorAnimation { To = Windows.UI.Color.FromArgb(255, r, g, bl), Duration = new Duration(TimeSpan.FromMilliseconds(ms)), EnableDependentAnimation = true, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(a, b); Storyboard.SetTargetProperty(a, "Color"); var sb = new Storyboard(); sb.Children.Add(a); sb.Begin();
#endif
    }
}
