namespace Kvn.Core;

/// When the app animates (owner 2026-12-01). The rule has two inputs and no focus: a picture that nobody can see is not drawn, and a picture that can be seen
/// is drawn at its normal rate whether or not the window has the keyboard focus (a window on the second monitor beside a game is looked at, not used).
/// There is no slower "unfocused" rate and no guess about visibility: the window reports its own state and the scene obeys it.
public static class AnimationPolicy
{
    public enum Drive { Stopped, Calm, Lively }

    /// The window can be seen: shown (not hidden in the tray) and not minimized. Focus is deliberately not a parameter.
    public static bool WindowVisible(bool shown, bool minimized) => shown && !minimized;

    /// What the connection picture does: nothing when the window is not visible or the page that holds the picture is not open; otherwise a lively
    /// frame rate while something moves (traffic, the pointer, a connect in progress) and a calm one when it only shows a steady state.
    public static Drive Decide(bool windowVisible, bool pageOpen, bool lively) => !windowVisible || !pageOpen ? Drive.Stopped : lively ? Drive.Lively : Drive.Calm;

    /// Seconds between frames; `double.PositiveInfinity` for Stopped (no frame is scheduled at all).
    public static double Interval(Drive drive, bool gpu) => drive switch
    {
        Drive.Lively => 1.0 / 30,
        Drive.Calm => gpu ? 1.0 / 12 : 1.0 / 8,   // the wave at rest moves slowly: on the owner's PC 16 frames a second cost ~5% of a core, 12 look the same
        _ => double.PositiveInfinity,
    };
}
