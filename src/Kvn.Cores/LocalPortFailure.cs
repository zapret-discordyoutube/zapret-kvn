using System.Text.RegularExpressions;
namespace Kvn.Cores;

/// A core that dies at start because a LOCAL port it was given could not be bound (the internal Clash API, a proxy port, a relay): not the server's fault, and never a reason to switch to another line or to shelve the server.
/// Found on a tester's PC 2026-12-02: «finish-start clash server: external controller listen error: listen tcp 127.0.0.1:19180: bind: Only one usage of each socket address (protocol/network address/port) is normally permitted» made the app leave a healthy server for
/// 1, 5 and 10 minutes. The port was free when it was chosen and taken (or reserved by Windows/Hyper-V) when the core bound it: the gap between «test» and «bind» cannot be closed from outside, so the start is retried on another port.
public static class LocalPortFailure
{
    static readonly Regex Bind = new(@"listen (?:tcp|udp)[46]? (?:\[[^\]]*\]|[\d.]+|\*):(?<port>\d{2,5}): bind: (?:Only one usage of each socket address|An attempt was made to access a socket in a way forbidden by its access permissions|address already in use)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// The local port a core could not bind, from its own words; null when the failure is something else.
    public static int? Detect(IEnumerable<string> lines)
    {
        foreach (var line in lines) { var m = Bind.Match(line ?? ""); if (m.Success && int.TryParse(m.Groups["port"].Value, out var port)) return port; }
        return null;
    }

    public const string Kind = "LocalPort";
    public static string Message(int port) => $"не удалось занять локальный порт {port}: его уже держит другая программа или он зарезервирован Windows";
}
