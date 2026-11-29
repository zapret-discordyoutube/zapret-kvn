namespace Kvn.Services.Diagnostics.PathTest;

/// Which hosts are checked. By default ONE selected server (the gate rule of the probes: by a button — one server); all saved ones (no repeats by host:port, naive first, at most `MaxServers`) only on the explicit tick.
/// The control host is not a saved server but an address that answers everywhere (the same as in the Android version).
public static class PathTestTargets
{
    public const int MaxServers = 6, ControlPort = 443;
    public const string ControlHost = "cp.cloudflare.com";

    public static IReadOnlyList<PathTarget> From(IEnumerable<StoredServer> servers, string? selectedId = null, bool allServers = false, string controlHost = ControlHost, int controlPort = ControlPort, int maxServers = MaxServers)
    {
        var nodes = servers.ToList();
        if (!allServers)
        {
            // One server: the selected one; no selection — the first naive, otherwise the first in order.
            var pick = nodes.FirstOrDefault(n => !string.IsNullOrEmpty(selectedId) && n.Id == selectedId) ?? nodes.FirstOrDefault(n => n.Scheme == "naive") ?? nodes.FirstOrDefault();
            nodes = pick is null ? new() : new() { pick };
        }
        var seen = new HashSet<string>(); var found = new List<PathTarget>();
        foreach (var node in nodes)
        {
            var host = (node.Server ?? "").Trim(); if (host.Length == 0) continue;
            int port = node.Port > 0 ? node.Port : 443;
            if (!seen.Add($"{host.ToLowerInvariant()}:{port}")) continue;
            found.Add(new PathTarget(Kvn.Services.Diagnostics.ServerAddressRegistry.NodeRef(node.Id), host, port, Kind: node.Scheme ?? ""));
        }
        var chosen = found.OrderBy(t => t.Kind == "naive" ? 0 : 1).Take(maxServers);
        return new[] { new PathTarget("ep-control", controlHost, controlPort, Control: true, Kind: "control") }.Concat(chosen).ToList();
    }
}
