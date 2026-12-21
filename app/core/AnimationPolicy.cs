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

    /// The calm loop of the connection button (owner 2026-12-21, the Android main button has the same: «лёгкие покачивания, покручивания, по кругу», «только на главной и только открытая», «включаем всегда»): the button leans towards a point that circles round it
    /// once in [IdlePeriodSeconds] and rocks a little in the plane of the screen, forever. It moves in steps, [IdleStepSeconds] apart, set from a timer (2026-12-21: an endless Composition animation made the in-process WinUI compositor draw every refresh of a 170 Hz monitor, 18 % of a core on the owner's PC; the steps cost what the calm wave already costs).
    /// It runs only while the window can be seen AND the page that holds the button is open; the system's «show animations» switch off stops it; so does a connect or a disconnect in progress (the button has its own motion then). Power saver does NOT stop it (the owner decided so
    /// for Android, and a PC on battery is the same case). Without a graphics card it does not run: a compositor loop costs 33-52 % of a core on the GPU-less test VM (measured 2026-11-29), which is not «light».
    public static bool IdleLoops(bool windowVisible, bool pageOpen, bool systemAnimations, bool busy, bool gpu) => windowVisible && pageOpen && systemAnimations && !busy && gpu;
    public const double IdlePeriodSeconds = 9, IdleTiltDegrees = 22, IdleRockDegrees = 4, IdleFadeInSeconds = 0.6, IdleFadeOutSeconds = 0.4, IdleStepSeconds = 1.0 / 12;
    /// The phase (radians, 0..2π) of the loop at [seconds] of a running clock: one round per [IdlePeriodSeconds].
    public static double IdlePhase(double seconds) => (seconds % IdlePeriodSeconds + IdlePeriodSeconds) % IdlePeriodSeconds / IdlePeriodSeconds * 2 * Math.PI;
    /// The fade after [dt] seconds: towards [target] (1 or 0) at the fade-in or fade-out speed, never past it.
    public static double IdleFade(double amount, double target, double dt)
    {
        dt = Math.Max(0, dt); if (target > amount) return Math.Min(target, amount + dt / IdleFadeInSeconds); return Math.Max(target, amount - dt / IdleFadeOutSeconds);
    }
    /// The lean (degrees) of the two tilt axes at [phase] radians and [amount] (0..1, the fade): the same circle the composition expression draws, kept here so a test can check it.
    public static (double X, double Y) IdleLean(double phase, double amount) => (amount * IdleTiltDegrees * Math.Cos(phase), amount * IdleTiltDegrees * Math.Sin(phase));
    public static double IdleRock(double phase, double amount) => amount * IdleRockDegrees * Math.Sin(2 * phase);

    /// Seconds between frames; `double.PositiveInfinity` for Stopped (no frame is scheduled at all).
    public static double Interval(Drive drive, bool gpu) => drive switch
    {
        Drive.Lively => 1.0 / 30,
        Drive.Calm => gpu ? 1.0 / 12 : 1.0 / 8,   // the wave at rest moves slowly: on the owner's PC 16 frames a second cost ~5% of a core, 12 look the same
        _ => double.PositiveInfinity,
    };
}
