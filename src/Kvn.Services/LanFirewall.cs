using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
namespace Kvn.Services;

/// The proxy for devices of the local network and the address of this PC. A console, a TV or a phone without its own VPN connect to the PC's local proxy. The core listens on all
/// addresses, but Windows cuts incoming connections from the network until there is an allowing rule. The rule is by the core's program and only for the local subnet
/// (`remoteip=localsubnet`): the proxy is not reachable from the internet or from foreign networks through this PC, even if the network is marked public.
/// Port of `platform/windows/lan_firewall.py`; the rule has its own name, the Python app's rule is never touched.
public static class LanFirewall
{
    public const string RuleName = "ZapretKVN Next LAN proxy";

    /// netsh commands: delete the earlier rules and, if enabled, add new ones (one per program).
    public static IReadOnlyList<string[]> RuleCommands(bool enabled, IEnumerable<string> programs)
    {
        var commands = new List<string[]> { new[] { "advfirewall", "firewall", "delete", "rule", $"name={RuleName}" } };
        if (enabled) foreach (var program in programs) commands.Add(new[] { "advfirewall", "firewall", "add", "rule", $"name={RuleName}", "dir=in", "action=allow", "enable=yes", $"program={program}", "protocol=TCP", "remoteip=localsubnet", "profile=any" });
        return commands;
    }

    static (int Code, string Output) Netsh(string[] args)
    {
        var psi = new ProcessStartInfo("netsh.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException("netsh не запустился");
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromSeconds(15))) { try { p.Kill(true); } catch (InvalidOperationException) { } throw new TimeoutException("netsh не ответил"); }
        return (p.ExitCode, (o.Result + e.Result).Trim());
    }

    /// Applies the rule; an empty result is success, otherwise netsh's own text. Never throws.
    public static string Apply(bool enabled, IEnumerable<string> programs)
    {
        var errors = new List<string>(); int index = 0;
        try
        {
            foreach (var command in RuleCommands(enabled, programs))
            {
                var (code, output) = Netsh(command);
                if (index++ > 0 && code != 0) errors.Add(output.Length > 0 ? output : $"код {code}");   // deleting a rule that is not there is not an error
            }
        }
        catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception) { errors.Add(e.Message); }
        return string.Join("; ", errors);
    }

    /// Whether the rule exists now (by its name).
    public static bool IsOpen() { try { return Netsh(new[] { "advfirewall", "firewall", "show", "rule", $"name={RuleName}" }).Code == 0; } catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception) { return false; } }

    /// The PC's private IPv4 addresses on working interfaces (no network or DNS needed); the tunnel's own adapter does not count: its address is unreachable for others.
    public static IReadOnlyList<string> LanAddresses(string? ownTunInterface = null)
    {
        var found = new List<string>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if ((ownTunInterface is not null && n.Name.Equals(ownTunInterface, StringComparison.OrdinalIgnoreCase)) || n.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase) || n.Name.StartsWith("xftun", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var a in n.GetIPProperties().UnicastAddresses)
            {
                if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue; var b = a.Address.GetAddressBytes();
                bool isPrivate = b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
                if (isPrivate && !found.Contains(a.Address.ToString())) found.Add(a.Address.ToString());
            }
        }
        return found;
    }
}
