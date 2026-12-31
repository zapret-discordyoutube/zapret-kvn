using System.Text.Json;
namespace Kvn.Services;

/// What stays open when the app itself moves to a faster server (the speed check). A download on the slow server is closed, so that the program asks for the rest through the new one; a call or a game is a UDP talk that would be cut for nothing: it
/// does not need the speed and lives on where it began. QUIC (443) and DNS are no talks. The same rule as Android `TalkFlows`. `Close`: the connections of the main server to close; `Talks`: how many talks go on.
public sealed record TalkFlows(IReadOnlyList<string> Close, int Talks)
{
    public static readonly TalkFlows None = new(Array.Empty<string>(), 0);
    /// A socket that only asked something (a time server, a probe) is no talk that a restart would cut.
    public const long TalkBytes = 10_000;
    public static bool IsTalk(string network, string port) => network.Equals("udp", StringComparison.OrdinalIgnoreCase) && port is not ("53" or "443" or "853");

    public static TalkFlows Of(JsonElement root, Func<IReadOnlyList<string>, bool> isOfMainServer)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("connections", out var all) || all.ValueKind != JsonValueKind.Array) return None; var close = new List<string>(); int talks = 0;
        foreach (var c in all.EnumerateArray())
        {
            if (!c.TryGetProperty("chains", out var chains) || !ProcessTrafficCollector.IsProxiedChain(chains) || !isOfMainServer(chains.EnumerateArray().Select(x => x.ToString()).ToList()) || !c.TryGetProperty("metadata", out var meta) || !c.TryGetProperty("id", out var id)) continue;
            string Text(string name) => meta.TryGetProperty(name, out var v) ? v.ToString() : ""; long Bytes(string name) => c.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
            if (!IsTalk(Text("network"), Text("destinationPort"))) close.Add(id.ToString()); else if (Bytes("upload") >= TalkBytes && Bytes("download") >= TalkBytes) talks++;
        }
        return new(close, talks);
    }
}
