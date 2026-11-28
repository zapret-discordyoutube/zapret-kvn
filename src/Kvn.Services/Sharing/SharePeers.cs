using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Sharing;

/// The address book of neighbours over the internet and the exchange of addresses between them (port of `share_peers.py`). Where the program takes neighbours from, in order: the book on disk (those that answered before); the
/// exchange (a known neighbour answers with a list of others it knows, `GET /zapret-share/1/peers`); the update queue server the program knows anyway. The book is not believed on its word: only a global address with a real port
/// gets in, an entry that does not answer or lies is struck out quickly, the book has a size limit, the file is read with every entry checked.
public sealed class PeerBook
{
    public const int MaxPeers = 200, MaxFileBytes = 64 * 1024, MaxShared = 20, StrikesToDrop = 3; public const double ForgetAfter = 30 * 86400;
    sealed class Entry { public double Ok, Seen, Strikes; }
    readonly string? _path; readonly Func<double> _now; readonly Random _rng; readonly bool _allowLocal; readonly object _lock = new(); readonly Dictionary<(string, int), Entry> _items = new();

    public PeerBook(string? path = null, Func<double>? now = null, Random? rng = null, bool allowLocal = false)
    {
        _path = path; _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0); _rng = rng ?? new Random(); _allowLocal = allowLocal; Load();
    }

    /// An address in the form of the book or null: not a global address and a bad port are not taken.
    public static (string Host, int Port)? CleanPeer(object? host, object? port, bool allowLocal = false)
    {
        if (host is not string h || port is bool || port is not (int or long)) return null; var p = Convert.ToInt64(port); if (p is < 1024 or > 65535) return null;
        var address = ShareProtocol.ParseStrict(h); if (address is null) return null; var scope = h.IndexOf('%') >= 0 ? h[h.IndexOf('%')..] : "";   // Python keeps the scope id in `str(address)`
        if (address.IsIPv4MappedToIPv6) { address = address.MapToIPv4(); scope = ""; }
        var ok = ShareProtocol.IsGlobal(address) || (allowLocal && (IPAddress.IsLoopback(address) || ShareProtocol.IsPrivate(address)));
        return ok ? (PyAddress(address) + scope, (int)p) : null;
    }

    /// `str(ipaddress.ip_address(...))`: IPv4 as it is, IPv6 in the shortest form.
    static string PyAddress(IPAddress a) => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? a.ToString() : a.ToString().ToLowerInvariant();

    void Load()
    {
        if (_path is null) return;
        JsonNode? loaded; try { if (new FileInfo(_path).Length > MaxFileBytes) return; loaded = JsonNode.Parse(File.ReadAllText(_path)); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return; }
        if (loaded is not JsonArray list) return;
        foreach (var item in list.Take(MaxPeers))
        {
            if (item is not JsonArray { Count: 5 } row) continue; object? Raw(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.TryGetValue<long>(out var l) ? l : v.TryGetValue<double>(out var d) ? d : v.TryGetValue<bool>(out var b) ? b : null) : null;
            var key = CleanPeer(Raw(row[0]), Raw(row[1]), _allowLocal); if (key is null) continue;
            var nums = new[] { Raw(row[2]), Raw(row[3]), Raw(row[4]) }; if (nums.Any(x => x is null or bool or string)) continue;
            _items[key.Value] = new Entry { Ok = Convert.ToDouble(nums[0]), Seen = Convert.ToDouble(nums[1]), Strikes = Convert.ToDouble(nums[2]) };
        }
        ForgetOld();
    }

    public void Save()
    {
        if (_path is null) return;
        JsonArray rows; lock (_lock) { rows = new JsonArray(); foreach (var (k, v) in _items) rows.Add(new JsonArray(k.Item1, k.Item2, v.Ok, v.Seen, v.Strikes)); }
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!); var tmp = _path + ".tmp"; File.WriteAllText(tmp, rows.ToJsonString(), new UTF8Encoding(false)); File.Move(tmp, _path, true);
    }

    public int Count { get { lock (_lock) return _items.Count; } }

    void ForgetOld() { var horizon = _now() - ForgetAfter; foreach (var k in _items.Where(kv => Math.Max(kv.Value.Ok, kv.Value.Seen) < horizon).Select(kv => kv.Key).ToList()) _items.Remove(k); }

    /// A new address into the book; true = accepted (or already there).
    public bool Add(object? host, object? port)
    {
        var key = CleanPeer(host, port, _allowLocal); if (key is null) return false;
        lock (_lock)
        {
            if (_items.ContainsKey(key.Value)) return true;
            if (_items.Count >= MaxPeers) { var worst = _items.OrderByDescending(kv => kv.Value.Strikes).ThenBy(kv => kv.Value.Ok).ThenBy(kv => kv.Value.Seen).First().Key; _items.Remove(worst); }   // room is needed: the worst goes (more failures, silent longer)
            _items[key.Value] = new Entry { Ok = 0, Seen = _now(), Strikes = 0 };
        }
        return true;
    }

    public void Good(string host, int port) { lock (_lock) if (_items.TryGetValue((host, port), out var e)) { e.Ok = _now(); e.Strikes = 0; } }

    public void Bad(string host, int port) { lock (_lock) if (_items.TryGetValue((host, port), out var e)) { e.Strikes++; if (e.Strikes >= StrikesToDrop) _items.Remove((host, port)); } }

    /// Whom to ask: those that answered lately first, then the rest; shuffled inside the groups.
    public List<(string Host, int Port)> Pick(int count, ISet<(string, int)>? exclude = null)
    {
        List<(string, int)> answered, rest;
        lock (_lock) { var known = _items.Keys.Where(k => exclude is null || !exclude.Contains(k)).ToList(); answered = known.Where(k => _items[k].Ok > 0).OrderByDescending(k => _items[k].Ok).ToList(); rest = known.Where(k => _items[k].Ok <= 0).ToList(); }
        var head = answered.Take(Math.Max(count * 2, count)).ToList(); Shuffle(head); Shuffle(rest);
        return head.Concat(rest).Take(count).ToList();
    }

    void Shuffle<T>(List<T> list) { for (int i = list.Count - 1; i > 0; i--) { int j = _rng.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); } }

    /// What to give a neighbour in the exchange: only those that answered at least once.
    public List<(string Host, int Port)> Sample(int count = MaxShared)
    {
        List<(string, int)> answered; lock (_lock) answered = _items.Where(kv => kv.Value.Ok > 0 && kv.Value.Strikes == 0).Select(kv => kv.Key).ToList();
        Shuffle(answered); return answered.Take(Math.Min(count, MaxShared)).ToList();
    }

    public IEnumerable<(string, int)> SampleAll() => Sample();

    /// The addresses, the product and the version from a neighbour's answer; everything extra or dishonest is dropped.
    public static (List<(string Host, int Port)> Peers, string Product, string Version) ParsePeerReply(byte[] raw, bool allowLocal = false)
    {
        var empty = (new List<(string, int)>(), "", ""); if (raw.Length > MaxFileBytes) return empty;
        JsonNode? data; try { data = JsonNode.Parse(new UTF8Encoding(false, true).GetString(raw)); } catch (Exception e) when (e is JsonException or DecoderFallbackException) { return empty; }
        if (data is not JsonObject o || o["peers"] is not JsonArray items) return empty;
        var found = new List<(string, int)>();
        foreach (var entry in items.Take(MaxShared * 2))
        {
            if (entry is not JsonArray { Count: 2 } pair) continue;
            object? Raw(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.TryGetValue<long>(out var l) ? l : v.TryGetValue<bool>(out var b) ? b : null) : null;
            var key = CleanPeer(Raw(pair[0]), Raw(pair[1]), allowLocal); if (key is not null && !found.Contains(key.Value)) found.Add(key.Value);
        }
        string Text(string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? (s.Length > 64 ? s[..64] : s) : "";
        return (found.Take(MaxShared).ToList(), Text("product"), Text("version"));
    }

    public static byte[] EncodePeerList(IReadOnlyList<(string Host, int Port)> peers, string product = "", string version = "")
    {
        var body = new JsonObject { ["peers"] = new JsonArray(peers.Take(MaxShared).Select(p => (JsonNode)new JsonArray(p.Host, p.Port)).ToArray()) };
        if (product.Length > 0 || version.Length > 0) { body["product"] = product; body["version"] = version; }
        return Encoding.UTF8.GetBytes(body.ToJsonString());
    }
}
