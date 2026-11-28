using System.Globalization;
namespace Kvn.Domain;

/// Python's `f"{x:.Nf}"` for a double: a tie (x.5 of the last digit, exactly representable) rounds to the EVEN digit, where .NET's "F" rounds it away from zero (1.25 -> "1.2" in Python, "1.3" in .NET).
public static class PyNumber
{
    public static string Fixed(double value, int digits) => Math.Round(value, digits, MidpointRounding.ToEven).ToString("F" + digits, CultureInfo.InvariantCulture);
}
