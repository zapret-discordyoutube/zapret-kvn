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

    /// netsh commands: delete the earlier rules and, if enabled, add new ones (one per program). `udp`: phones use this PC (owner 2026-12-17), so UDP of the SOCKS5 associations (calls, games) comes in too, from the local subnet only.
    public static IReadOnlyList<string[]> RuleCommands(bool enabled, IEnumerable<string> programs, bool udp = false, string ruleName = RuleName, int tcpPort = 0, int udpPort = 0)
    {
        var commands = new List<string[]> { new[] { "advfirewall", "firewall", "delete", "rule", $"name={ruleName}" } };
        if (enabled)
            foreach (var program in programs)
                foreach (var protocol in udp ? new[] { "TCP", "UDP" } : new[] { "TCP" })
                    commands.Add(new[] { "advfirewall", "firewall", "add", "rule", $"name={ruleName}", "dir=in", "action=allow", "enable=yes", $"program={program}", $"protocol={protocol}", "remoteip=localsubnet", "profile=any" }
                        .Concat((protocol == "TCP" ? tcpPort : udpPort) is > 0 and var port ? new[] { $"localport={port}" } : Array.Empty<string>()).ToArray());
        return commands;
    }

    /// The PowerShell text that removes the inbound BLOCK rules Windows itself made for exactly these programs (found 2026-12-17 on win10: «sing-box.exe | Block» for the core, so the phones' port stayed closed under
    /// our allow rule). Windows makes such a pair when its «allow access?» prompt for a program that listens on the network is cancelled; a block rule wins over any allow rule, so sharing on the network can never work
    /// while it is there. Only Block + Inbound + the exact program path: the person's other rules and every allow rule stay. Prints the number removed.
    public static string RemoveBlockingRulesScript(IEnumerable<string> programs)
    {
        string Quote(string s) => "'" + s.Replace("'", "''") + "'";
        var list = string.Join(",", programs.Select(Quote));
        return "$p = @(" + list + "); $n = 0; Get-NetFirewallApplicationFilter | Where-Object { $f = $_.Program; $p | Where-Object { $_ -ieq $f } } | ForEach-Object { $_ | Get-NetFirewallRule } | "
            + "Where-Object { $_.Action -eq 'Block' -and $_.Direction -eq 'Inbound' } | ForEach-Object { $_ | Remove-NetFirewallRule; $n++ }; $n";
    }

    static (int Code, string Output) PowerShell(string script)
    {
        var psi = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException("powershell не запустился");
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromSeconds(30))) { try { p.Kill(true); } catch (InvalidOperationException) { } throw new TimeoutException("powershell не ответил"); }
        return (p.ExitCode, (o.Result + e.Result).Trim());
    }

    /// Block rules removed by the last `Apply` (0 = there were none).
    public static int LastBlocksRemoved { get; private set; }
    /// The last `Apply` found everything in place and changed nothing.
    public static bool LastUntouched { get; private set; }

    /// Where Windows keeps its firewall rules: one text value per rule, readable by everybody.
    const string RulesKey = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";
    /// The rules as Windows stores them (value name, text), or null when they cannot be read. A few milliseconds; the PowerShell cmdlets walk the same list for 6 to 27 seconds.
    public static IReadOnlyList<(string Id, string Text)>? StoredRules()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(RulesKey); if (key is null) return null;
            return key.GetValueNames().Select(n => (n, key.GetValue(n, "", Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "")).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    /// `Open`: exactly our allow rules are there for every program and protocol. `Blocks`: ids of the inbound block rules Windows made for these programs.
    public sealed record RulesState(bool Open, IReadOnlyList<string> Blocks);

    /// Reads one stored rule («v2.33|Action=Allow|Active=TRUE|Dir=In|Protocol=6|App=C:\…\sing-box.exe|RA4=LocalSubnet|RA6=LocalSubnet|Name=…|»).
    static ILookup<string, string> Fields(string text) =>
        text.Split('|').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToLookup(p => p[0], p => p[1], StringComparer.OrdinalIgnoreCase);

    /// Pure. The settings used to be applied at EVERY start (PowerShell over all rules, delete, four additions). On the owner's PC that took 7 to 28 s and ended together with the connect in each of five starts (2026-12-22/23); on win10 the same work takes 1.4 s and
    /// holds no connection, so it is one more thing that waited there, not the proven cause. Rules that are right already are left alone.
    public static RulesState Judge(IEnumerable<(string Id, string Text)> stored, IReadOnlyCollection<string> programs, bool udp, string ruleName = RuleName, int tcpPort = 0, int udpPort = 0)
    {
        var wanted = programs.SelectMany(p => (udp ? new[] { "6", "17" } : new[] { "6" }).Select(proto => (p.ToLowerInvariant(), proto))).ToHashSet(); var have = new HashSet<(string, string)>(); var blocks = new List<string>(); bool exact = true;
        foreach (var (id, text) in stored)
        {
            if (!text.Contains("App=", StringComparison.OrdinalIgnoreCase) && !text.Contains(ruleName, StringComparison.Ordinal)) continue;   // hundreds of rules of Windows and of store apps
            var r = Fields(text); string One(string k) => r[k].FirstOrDefault() ?? ""; bool Is(string k, string v) => One(k).Equals(v, StringComparison.OrdinalIgnoreCase); var app = Environment.ExpandEnvironmentVariables(One("App")).ToLowerInvariant();
            if (One("Name") == ruleName)
            {
                int port = Is("Protocol", "17") ? udpPort : tcpPort; bool portGood = port > 0 ? r["LPort"].SequenceEqual(new[] { port.ToString() }) : !r.Contains("LPort");
                bool good = Is("Action", "Allow") && Is("Active", "TRUE") && Is("Dir", "In") && Is("RA4", "LocalSubnet") && portGood && !r.Contains("Profile") && wanted.Contains((app, One("Protocol")));
                if (!good || !have.Add((app, One("Protocol")))) exact = false;
            }
            else if (Is("Action", "Block") && Is("Active", "TRUE") && Is("Dir", "In") && programs.Any(p => p.Equals(app, StringComparison.OrdinalIgnoreCase))) blocks.Add(id);
        }
        return new(exact && have.SetEquals(wanted), blocks);
    }

    /// Removes the named rules only: no walk over all of them.
    public static string RemoveRulesScript(IEnumerable<string> ids) => "$n = 0; foreach ($i in @(" + string.Join(",", ids.Select(i => "'" + i.Replace("'", "''") + "'")) + ")) { Remove-NetFirewallRule -Name ([WildcardPattern]::Escape($i)) -ErrorAction Stop; $n++ }; $n";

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
    public static string Apply(bool enabled, IEnumerable<string> programs, bool udp = false, string ruleName = RuleName, int tcpPort = 0, int udpPort = 0)
    {
        var errors = new List<string>(); int index = 0; var list = programs.ToList(); LastBlocksRemoved = 0; LastUntouched = false;
        try
        {
            bool known = false;
            if (enabled && list.Count > 0 && StoredRules() is { } stored)
            {
                var state = Judge(stored, list, udp, ruleName, tcpPort, udpPort); known = state.Blocks.Count == 0;
                if (!known)
                {
                    int count = state.Blocks.Count; PowerShell(RemoveRulesScript(state.Blocks)); var after = StoredRules() is { } again ? Judge(again, list, udp, ruleName, tcpPort, udpPort) : state;   // what is left is judged by the rules themselves
                    if (after.Blocks.Count == 0) { known = true; LastBlocksRemoved = count; }
                }
                if (known && state.Open) { LastUntouched = LastBlocksRemoved == 0; return ""; }
            }
            if (enabled && list.Count > 0 && !known)
            {
                var (code, output) = PowerShell(RemoveBlockingRulesScript(list));
                if (code == 0 && int.TryParse(output.Split('\n').LastOrDefault()?.Trim(), out var removed)) LastBlocksRemoved = removed; else errors.Add("запрещающие правила Windows не убраны: " + (output.Length > 0 ? output : $"код {code}"));
            }
            foreach (var command in RuleCommands(enabled, list, udp, ruleName, tcpPort, udpPort))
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
        var found = new List<LanCandidate>();
        foreach (var n in Kvn.Cores.NetworkAdapters.All())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if ((ownTunInterface is not null && n.Name.Equals(ownTunInterface, StringComparison.OrdinalIgnoreCase)) || n.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase) || n.Name.StartsWith("xftun", StringComparison.OrdinalIgnoreCase)) continue;
            if (Kvn.Cores.NetworkAdapters.Properties(n) is not { } props) continue;
            bool gateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            foreach (var a in props.UnicastAddresses)
                if (a.Address.AddressFamily == AddressFamily.InterNetwork) found.Add(new LanCandidate(n.Name, a.Address.ToString(), a.PrefixLength, gateway));
        }
        return RankLanAddresses(found);
    }

    /// One IPv4 address of a working adapter, as `LanAddresses` sees it.
    public sealed record LanCandidate(string Interface, string Address, int PrefixLength, bool HasGateway);

    /// The addresses another device of the home can reach, the right one first (owner 2026-12-17: the phone's QR code carried 192.168.56.1, the VirtualBox host-only network, on a PC with eleven adapters:
    /// VirtualBox, VMware, Hyper-V switches, WSL, WireGuard and Tailscale; only the adapter to the home router has a default gateway). Private IPv4 only; a /32 is a point-to-point tunnel nobody at home can reach;
    /// the adapters with a gateway come first, and when there are any, the ones without are left out (they are virtual networks inside this PC).
    public static IReadOnlyList<string> RankLanAddresses(IEnumerable<LanCandidate> candidates)
    {
        static bool Private(string address) { var b = IPAddress.Parse(address).GetAddressBytes(); return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168); }
        var usable = candidates.Where(c => IPAddress.TryParse(c.Address, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && Private(c.Address) && c.PrefixLength < 32).ToList();
        var withGateway = usable.Where(c => c.HasGateway).ToList();
        return (withGateway.Count > 0 ? withGateway : usable).Select(c => c.Address).Distinct().ToList();
    }
}
