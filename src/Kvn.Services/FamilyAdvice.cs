using System.Net;
using System.Net.Sockets;
namespace Kvn.Services;

/// What to tell the person when a connection over IPv4 failed (owner decision 2026-11-29, the same words as on Android): the setting that could help is named, and only a button the person presses changes it. Nothing here changes a setting.
public enum FamilyAdviceKind { None, SwitchOff, NoNetworkIpv6 }

public static class FamilyAdvice
{
    public const string SwitchOffText = "IPv4 до сервера не ответил. У сервера есть IPv6, а «IPv6 к серверу первым» выключено.";
    public const string NoNetworkText = "IPv4 до сервера не ответил. У сети сейчас нет IPv6.";
    public const string ButtonText = "Включить IPv6 к серверу первым";

    /// `familyMode`: the setting ("auto" = «IPv6 к серверу первым» on, "v4" = off or the strict IPv4, "v6" = the strict IPv6, which never ran over IPv4). A server without an IPv6 address has nothing to advise.
    public static FamilyAdviceKind Decide(string familyMode, bool uplinkHasIpv6, bool serverHasIpv6)
    {
        if (!serverHasIpv6) return FamilyAdviceKind.None;
        return familyMode switch { "v4" => FamilyAdviceKind.SwitchOff, "auto" => uplinkHasIpv6 ? FamilyAdviceKind.None : FamilyAdviceKind.NoNetworkIpv6, _ => FamilyAdviceKind.None };
    }

    /// The failure says the server did not answer over the path that was tried: a timeout, or a start check that gave no code. A code that shows the server DID answer (it refused the login, the certificate, the pin) is not an IPv4 problem.
    public static bool FailureLooksLikeNoAnswer(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage)) return false;
        var code = Kvn.Cores.RuntimeErrors.Classify(errorMessage).Code;
        return code is "TARGET_NETWORK_TIMEOUT" or "CORE_UNCLASSIFIED";
    }

    public static string? TextOf(FamilyAdviceKind kind) => kind switch { FamilyAdviceKind.SwitchOff => SwitchOffText, FamilyAdviceKind.NoNetworkIpv6 => NoNetworkText, _ => null };

    public static bool HasIpv6(IEnumerable<string> addresses) => addresses.Any(a => IPAddress.TryParse(a, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 && !ip.IsIPv4MappedToIPv6);
}
