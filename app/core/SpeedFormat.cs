using System.Globalization;
namespace Kvn.Core;

/// How the live speed is written: megabits with one decimal, or whole kilobits for a person who needs to see everything below 100 kbit/s (a user's wish passed on by the owner 2026-12-25). Speeds are kept in megabits everywhere;
/// only the text changes here, so the peaks and the history of older versions need no conversion.
public static class SpeedFormat
{
    public const int Mbit = 0, Kbit = 1;
    public static string Unit(int unit) => unit == Kbit ? "Кбит/с" : "Мбит/с";
    public static double InUnit(double mbit, int unit) => unit == Kbit ? mbit * 1000 : mbit;
    /// Megabits as they always were («12,4»). Kilobits are whole; from five digits on they are grouped («12 400»), and a trickle under one kilobit is still seen («0,3»): a zero means that nothing moves.
    public static string Number(double mbit, int unit)
    {
        if (unit != Kbit) return mbit.ToString("0.0", CultureInfo.CurrentCulture);
        double kbit = mbit * 1000; if (kbit < 0.05) return "0"; if (kbit < 0.95) return kbit.ToString("0.0", CultureInfo.CurrentCulture);
        long whole = (long)Math.Round(kbit); return whole < 10_000 ? whole.ToString(CultureInfo.InvariantCulture) : whole.ToString("#,0", Grouped);
    }
    public static string WithUnit(double mbit, int unit) => $"{Number(mbit, unit)} {Unit(unit)}";
    static readonly NumberFormatInfo Grouped = new() { NumberGroupSeparator = ((char)0xA0).ToString(), NumberGroupSizes = [3] };
    /// The marks of the dial, in megabits: the kilobit dial has more of them at its slow end.
    public static IReadOnlyList<double> DialMarks(int unit) => unit == Kbit ? KbitMarks : MbitMarks;
    static readonly double[] MbitMarks = [0, 1, 10, 50, 100, 250, 500, 1000], KbitMarks = [0, 0.01, 0.1, 1, 10, 100, 500, 1000];
    /// Thousands of kilobits are written short («10к»): «1000000» ran over the ticks and nobody could count its zeros.
    public static string DialMark(double mbit, int unit) { double v = InUnit(mbit, unit); return unit == Kbit && v >= 1000 ? (v / 1000).ToString("0", CultureInfo.InvariantCulture) + "к" : v.ToString("0", CultureInfo.InvariantCulture); }
    /// How wide a written number is, in parts of its font size: all digits are equally wide and the separators are narrow. The unit stands after the number by this width, so the gap is the same for «40», «0,0» and «943 000», and it does not shake while the digits change.
    public static double WidthInEm(string number) { int digits = number.Count(char.IsAsciiDigit); return 0.565 * digits + 0.28 * (number.Length - digits); }
}
