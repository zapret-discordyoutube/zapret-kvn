using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services.Reports;

/// A connection to a server of the person's own that WORKED (owner 2026-12-26: «только без адреса и имени сервера»). Until then such a server was reported only when it failed, so nobody could see whether a fix helped a person who does not write
/// back. The record has no place for an address, a name, a key or a network: it cannot carry them even by mistake. Contract `foreign_connected` schema 1, the same as Android `ForeignConnectedRecord`.
public sealed record ForeignConnectedRecord(string ReportId, string Protocol, long ObservedAtMs, string AppVersion) : ILineFactRecord
{
    public const string KindName = "foreign_connected"; public const int Schema = 1;
    static readonly Regex ProtocolRe = new("^[a-z0-9]{1,16}\\z", RegexOptions.Compiled);
    public string Kind => KindName;
    public bool IsValid => ReportId.Length == 32 && ProtocolRe.IsMatch(Protocol);

    public JsonObject Json(string installId, string appName, string platform, string sentVia, long clockOffsetMs = 0) => new()
    {
        ["kind"] = KindName, ["schema"] = Schema, ["install_id"] = installId, ["report_id"] = ReportId, ["app"] = new JsonObject { ["name"] = appName, ["version"] = AppVersion, ["platform"] = platform },
        ["sent_via"] = sentVia, ["observed_at"] = ReportContract.IsoUtc(ObservedAtMs + clockOffsetMs), ["protocol"] = Protocol,
    };
}

/// How often it is said: once an hour per protocol, and at once after a failure of that protocol (that success is the answer to «did it help?»).
public sealed class ForeignConnectedGate
{
    public const long RepeatMs = 3600 * 1000;
    readonly Dictionary<string, long> _told = new(); readonly object _gate = new();
    public bool Take(string protocol, long nowMs) { lock (_gate) { if (_told.TryGetValue(protocol, out var at) && nowMs - at is >= 0 and < RepeatMs) return false; _told[protocol] = nowMs; return true; } }
    public void Failed(string protocol) { lock (_gate) _told.Remove(protocol); }
}

/// When a server has proven itself: a connection opened after the connect went through it and brought something back. «Connected» alone proves nothing: the AmneziaWG core runs just as well when the server never answers.
/// Reads the list of connections the app already takes every two seconds, no request of its own.
public sealed class ServerProof
{
    readonly object _gate = new(); string? _protocol; long _sinceMs;
    /// A connect ended well at this moment; the connections of the server before it do not count.
    public void Wait(string protocol, long sinceMs) { lock (_gate) { _protocol = protocol; _sinceMs = sinceMs; } }
    public void Stop() { lock (_gate) _protocol = null; }

    /// The protocol of the server, once, when the reading holds the proof. `throughServer`: the chain ends at the main server and not at the server of a service.
    public string? Observe(JsonElement root, Func<IReadOnlyList<string>, bool> throughServer)
    {
        lock (_gate)
        {
            if (_protocol is not { } protocol || root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("connections", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            foreach (var c in list.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("download", out var d) || !d.TryGetInt64(out var down) || down <= 0) continue;
                if (!c.TryGetProperty("start", out var s) || s.ValueKind != JsonValueKind.String || !DateTimeOffset.TryParse(s.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var start) || start.ToUnixTimeMilliseconds() < _sinceMs) continue;
                if (!c.TryGetProperty("chains", out var chains) || !ProcessTrafficCollector.IsProxiedChain(chains) || !throughServer(chains.EnumerateArray().Select(x => x.GetString() ?? "").ToList())) continue;
                _protocol = null; return protocol;
            }
            return null;
        }
    }
}
