namespace Kvn.Core;

/// The shape of the line between this PC and the server on the dashboard (owner 2026-12-01, design «Волна»): before the button the traffic is a ragged white wave, after it a clean blue sine, the height follows the speed.
/// Pointer ripples and the connect burst are added on top as travelling, fading wave packets. Everything here is plain arithmetic so it can be proven without a window; the control only draws the points this gives.
public static class WaveField
{
    /// A disturbance born at `X` at time `At` (seconds): it spreads both ways at `Speed` px/s, fades with `Fade` per second and carries ripples of `Wavelength` px.
    public readonly record struct Ripple(double X, double At, double Amp);
    public const double RippleSpeed = 260, RippleFade = 1.7, RippleWidth = 36, RippleWavelength = 6.5, RippleLife = 3.2;

    /// The wave height (px, negative = up) at `x`: zero at both ends (the nodes), `level` 0..1 is the speed on the dial's scale, `phase` runs with time and speed.
    public static double Y(double x, double x0, double x1, double buttonX, double level, double phase, double now, IReadOnlyList<Ripple> ripples, double hoverX = double.NaN, double hoverAmp = 0)
    {
        double u = (x - x0) / (x1 - x0); if (u <= 0 || u >= 1) return 0;
        double env = Math.Pow(Math.Sin(Math.PI * u), 0.6), amp = 2.5 + 28 * Math.Clamp(level, 0, 1);
        double raw = Math.Clamp((buttonX + 70 - x) / 140, 0, 1);   // 1 well before the button, 0 well after it: the noise dies out around the button
        double clean = Math.Sin(x * 0.060 - phase) + 0.35 * Math.Sin(x * 0.037 + phase * 0.6);
        double rag = raw * (0.5 * Math.Sin(x * 0.29 + phase * 2.1) * Math.Sin(x * 0.11 - phase * 1.3) + 0.3 * Math.Sin(x * 0.71 + phase * 3.3));
        double y = amp * env * (clean * (1 - 0.3 * raw) + rag);
        foreach (var r in ripples)
        {
            double age = now - r.At; if (age < 0 || age > RippleLife) continue;
            double front = age * RippleSpeed, d = Math.Abs(x - r.X) - front, fade = Math.Exp(-age * RippleFade);
            y += r.Amp * fade * Math.Exp(-(d / RippleWidth) * (d / RippleWidth)) * Math.Sin(d / RippleWavelength) * env;
        }
        if (!double.IsNaN(hoverX) && hoverAmp > 0) { double d = (x - hoverX) / 44; y += hoverAmp * Math.Exp(-d * d) * Math.Sin(x * 0.33 - phase * 5) * env; }
        return y;
    }

    /// How fast a connection's bead travels the line, in line lengths per second: a trickle drifts, a busy flow runs (logarithmic: 20 MB/s is not 10000 times faster than 2 KB/s).
    public static double BeadSpeed(double bytesPerSecond) => 0.04 + 0.22 * Math.Clamp(Math.Log10(1 + Math.Max(0, bytesPerSecond) / 2000) / 4, 0, 1);

    /// Bead radius in px: 4.5 for a trickle up to 8 for a heavy flow (a real run showed 3-px beads vanish on the wave; this is big enough to read as a connection, not as dust).
    public static double BeadRadius(double bytesPerSecond) => 4.5 + 3.5 * Math.Clamp(Math.Log10(1 + Math.Max(0, bytesPerSecond) / 1000) / 4, 0, 1);

    /// Where a NEW connection's bead starts on the wave (0..0.8 of the way), from its id: connections that open together (a page opens six) would all start at the PC and sit on top of each other, so they are spread. Stable for an id, no randomness.
    public static double BeadStart(string id)
    {
        uint h = 2166136261; foreach (var c in id ?? "") h = (h ^ c) * 16777619;
        return (h % 1000) / 1000.0 * 0.8;
    }

    /// The bead under the pointer: the nearest one within `reach` px, or -1.
    public static int Nearest(IReadOnlyList<(double X, double Y)> beads, double px, double py, double reach)
    {
        int best = -1; double bestD = reach * reach;
        for (int i = 0; i < beads.Count; i++) { double dx = beads[i].X - px, dy = beads[i].Y - py, d = dx * dx + dy * dy; if (d <= bestD) { bestD = d; best = i; } }
        return best;
    }

    /// The text of a bead's tooltip: who, where to, how fast, through the tunnel or past it. Shown on the screen only (it never leaves the device).
    public static string Describe(string exe, string host, double bytesPerSecond, bool tunnel)
    {
        string speed = bytesPerSecond >= 1_000_000 ? $"{bytesPerSecond / 1_000_000:0.0} МБ/с" : bytesPerSecond >= 1000 ? $"{bytesPerSecond / 1000:0} КБ/с" : bytesPerSecond > 0 ? $"{bytesPerSecond:0} Б/с" : "тихо";
        return $"{exe}{(host.Length > 0 ? " → " + host : "")}\n{speed} · {(tunnel ? "через туннель" : "мимо туннеля")}";
    }
}
