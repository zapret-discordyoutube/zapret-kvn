using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kvn.Domain;
namespace Kvn.Runtime;

/// What the real core says about the WARP entry hop, counted per connect (port of `network/warp_hop_health.py`). The hop's tunnel needs a few seconds after the connect, and on a network that blocks the WARP UDP ports it never comes up:
/// the core then answers every connection with `endpoint not initialized`. This class reads the core's own lines about the hop, keeps the counts, and says once, in plain words, when the tunnel is clearly not coming up.
/// Addresses never leave a line: only ports and counts are kept.
public sealed class WarpHopHealth
{
    public const string Hop = "kvn-warp-entry", Api = "kvn-warp-api";
    static readonly Regex Retry = new(@"endpoint/warp\[kvn-warp-entry\]: WARP handshake did not answer at \S*?:(\d+), trying", RegexOptions.Compiled);
    const string NotReady = "using outbound/warp[kvn-warp-entry]: endpoint not initialized";
    static readonly Regex Lookup = new(@"using outbound/warp\[kvn-warp-entry\]: lookup .*deadline exceeded", RegexOptions.Compiled), Registration = new(@"endpoint/warp\[kvn-warp-entry\]: Post ", RegexOptions.Compiled);
    // A MASQUE candidate that stayed silent: the rotation of a running tunnel says "WARP candidate masque-x did not answer", the start of a tunnel that never answered says "WARP handshake did not answer at masque-x" (real captures of both forms).
    static readonly Regex CandidateFailed = new(@"endpoint/warp\[kvn-warp-entry\]: (?:WARP candidate masque-\S+(?: sni=\S+)? did not answer|WARP handshake did not answer at masque-\S+(?: sni=\S+)?, trying)", RegexOptions.Compiled);
    static readonly Regex Answered = new(@"endpoint/warp\[kvn-warp-entry\]: WARP tunnel answered at \S*?:(\d+) \(attempt (\d+)\)", RegexOptions.Compiled);
    /// Enough evidence to tell the user: the tunnel is not coming up (not just slow). The start recovery tries four candidates, 4 s each: only after four unanswered handshakes is the tunnel given up.
    public const int NotReadyLimit = 5, RetryLimit = 4, LookupLimit = 3;
    public const string TunnelDown = "Вход через WARP не поднимается: туннель WARP не отвечает. Возможно, сеть блокирует UDP-порты WARP (2408, 500, 1701, 4500). Выключите вход через WARP или смените сеть.";
    public const string LookupStuck = "Вход через WARP: не удаётся определить адрес сервера. Выключите вход через WARP или выберите другой сервер.";
    public const string ProbeUrl = "http://cp.cloudflare.com/generate_204";

    public int HandshakeRetries, NotInitialized, LookupTimeouts, RegistrationErrors, CandidatesFailed; public List<int> PortsTried { get; } = new(); readonly HashSet<string> _told = new();

    /// Count one core line; returns a message for the user the first time a limit is crossed.
    public string? Observe(string line)
    {
        if (!line.Contains(Hop, StringComparison.Ordinal) && !line.Contains(Api, StringComparison.Ordinal)) return null;
        var retry = Retry.Match(line);
        if (retry.Success) { HandshakeRetries++; int port = int.Parse(retry.Groups[1].Value); if (!PortsTried.Contains(port)) PortsTried.Add(port); }
        else if (line.Contains(NotReady, StringComparison.Ordinal)) NotInitialized++;
        else if (Lookup.IsMatch(line)) LookupTimeouts++;
        else if (Registration.IsMatch(line)) RegistrationErrors++;
        else if (CandidateFailed.IsMatch(line)) { CandidatesFailed++; return null; }
        else return null;
        if ((NotInitialized >= NotReadyLimit || HandshakeRetries >= RetryLimit) && _told.Add("down")) return TunnelDown;
        if (LookupTimeouts >= LookupLimit && _told.Add("lookup")) return LookupStuck;
        return null;
    }

    /// A log line for the core's own words about the start of the tunnel, with the seconds since the connect. Ports only, never addresses.
    public string? Timeline(string line, double seconds)
    {
        if (!line.Contains(Hop, StringComparison.Ordinal)) return null;
        var retry = Retry.Match(line); if (retry.Success) return $"рукопожатие WARP не ответило на порту {retry.Groups[1].Value}, пробуется следующий адрес ({PyNumber.Fixed(seconds, 0)} с после подключения)";
        var answered = Answered.Match(line); if (answered.Success) return $"туннель WARP ответил на порту {answered.Groups[1].Value}, попытка {answered.Groups[2].Value} ({PyNumber.Fixed(seconds, 0)} с после подключения)";
        return null;
    }

    public string Summary(int seconds) => $"[warp-entry] итог за {seconds} с после подключения: повторов рукопожатия={HandshakeRetries} (порты {(PortsTried.Count > 0 ? string.Join(",", PortsTried) : "-")}), отказов «endpoint not initialized»={NotInitialized}, таймаутов поиска адреса={LookupTimeouts}, ошибок регистрации={RegistrationErrors}";

    /// The probe vocabulary word for how the app's own account registration ended.
    public static string RegistrationResult(bool ok, string detail)
    {
        if (ok) return "answered"; var l = detail.ToLowerInvariant();
        if (l.Contains("reset") || l.Contains("forcibly closed") || l.Contains("eof")) return "reset"; if (l.Contains("refused")) return "refused"; if (l.Contains("timeout") || l.Contains("timed out")) return "timeout"; return "unknown";
    }

    /// The first seconds of the tunnel: refusals or unanswered handshakes mean it is not coming up.
    public string TunnelResult() => NotInitialized > 0 || HandshakeRetries >= RetryLimit ? "timeout" : "answered";

    /// One real request through the app's local HTTP proxy: does traffic cross the connection (and so the hop) at all? The request leaves through the VPN server like any page the user opens.
    public static async Task<bool> TrafficPassesThroughAsync(int port, TimeSpan? timeout = null)
    {
        using var http = new HttpClient(new SocketsHttpHandler { Proxy = new System.Net.WebProxy($"http://127.0.0.1:{port}"), UseProxy = true }) { Timeout = timeout ?? TimeSpan.FromSeconds(8) };
        try { using var reply = await http.GetAsync(ProbeUrl); return (int)reply.StatusCode is >= 200 and < 400; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }
}

/// The WARP account the service hands over in the subscription (port of `network/warp_delivery.py`, docs/WARP_ACCOUNT_DELIVERY.md): base64 of a JSON with the two files the core reads (`warp-entry-profile.json` and its `.masque` account). The payload
/// is checked with the same rules the core's loaders apply and the files are written only where an account is missing (a working account on the device is never replaced, unless the payload says `"replace": true` and is a new one).
/// Nothing from the payload is ever logged: it holds private keys and device tokens.
public static class WarpDelivery
{
    public const string Header = "zapret-warp-account", AccountFile = "warp-entry-profile.json", DeliveredFile = AccountFile + ".delivered"; public const int Schema = 1, MaxHeaderBytes = 32 * 1024;
    public sealed record Outcome(string Status, string Detail = "", bool WroteWireGuard = false, bool WroteMasque = false);
    public static string MasqueAccountPath(string wireguardAccount) => wireguardAccount + ".masque";

    /// What `account_file_ready` requires of the WireGuard file.
    public static bool WireGuardOk(JsonNode? document)
    {
        if (document is not JsonObject d) return false;
        var addresses = ((d["interface"] is JsonObject i && Kvn.Import.LinkParser.Truthy(i) ? i : null)?["addresses"]) as JsonObject;
        return Kvn.Import.LinkParser.Truthy(d["private_key"]) && Kvn.Import.LinkParser.Truthy(d["peers"]) && addresses is not null && Kvn.Import.LinkParser.Truthy(addresses["v4"]);
    }
    /// What the core's MASQUE loader requires.
    public static bool MasqueOk(JsonNode? document) => document is JsonObject d && new[] { "private_key", "endpoint_pub_key", "ipv4" }.All(k => d[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0);
    public static bool AccountFileReady(string path) { try { return WireGuardOk(JsonNode.Parse(File.ReadAllText(path))); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return false; } }
    public static bool MasqueFileReady(string path) { try { return MasqueOk(JsonNode.Parse(File.ReadAllText(path))); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return false; } }

    /// Python's `json.dump(..., separators=(",", ":"))` with its default `ensure_ascii`: non-ASCII characters are escaped.
    static string Compact(JsonNode node)
    {
        var text = node.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }); var sb = new StringBuilder();
        foreach (var c in text) { if (c < 128) sb.Append(c); else sb.Append("\\u").Append(((int)c).ToString("x4")); }
        return sb.ToString();
    }

    public static void Write(string path, JsonNode document)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); var tmp = Path.Combine(Path.GetDirectoryName(path)!, ".warp-delivered-" + Guid.NewGuid().ToString("N")[..8]);
        try { File.WriteAllText(tmp, Compact(document), new UTF8Encoding(false)); File.Move(tmp, path, true); } catch { try { File.Delete(tmp); } catch (IOException) { } throw; }
    }

    /// Take the accounts from the subscription's headers into the app's data folder.
    public static Outcome Apply(IReadOnlyDictionary<string, string> headers, string directory)
    {
        var value = headers.FirstOrDefault(kv => string.Equals(kv.Key, Header, StringComparison.OrdinalIgnoreCase)).Value; if (value is null) return new("none");
        if (value.Length > MaxHeaderBytes) return new("invalid", "the header is too large");
        JsonNode? payload; var text = value.Trim();
        try { if (text.Length % 4 != 0 || !Regex.IsMatch(text, "^[A-Za-z0-9+/]*={0,2}$")) throw new FormatException(); payload = JsonNode.Parse(new UTF8Encoding(false, true).GetString(Convert.FromBase64String(text))); }
        catch (Exception e) when (e is FormatException or JsonException or DecoderFallbackException) { return new("invalid", "the header is not base64 of JSON"); }
        if (payload is not JsonObject p || !(p["v"] is JsonValue v && v.TryGetValue<long>(out var version) && version == Schema)) return new("invalid", "unknown schema");
        var wireguard = p["wireguard"]; var masque = p["masque"]; if (!WireGuardOk(wireguard) || !MasqueOk(masque)) return new("invalid", "the payload lacks an account");
        var account = Path.Combine(directory, AccountFile); var masqueFile = MasqueAccountPath(account); var digest = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(new string(text.Where(c => c < 128).ToArray())))).ToLowerInvariant();
        var delivered = Path.Combine(directory, DeliveredFile); bool wantReplace = Kvn.Import.LinkParser.Truthy(p["replace"]); bool replace;
        try { replace = wantReplace && File.ReadAllText(delivered).Trim() != digest; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { replace = wantReplace; }
        bool wroteWg = false, wroteMq = false;
        if (replace || !AccountFileReady(account)) { Write(account, wireguard!); wroteWg = true; }
        if (replace || !MasqueFileReady(masqueFile)) { Write(masqueFile, masque!); wroteMq = true; }
        if (wroteWg || wroteMq)
        {
            try { File.Delete(account + ".edge"); } catch (IOException) { }   // an edge remembered for the old account says nothing about the new one
            File.WriteAllText(delivered, digest, Encoding.ASCII); return new("written", "", wroteWg, wroteMq);
        }
        return new("kept");
    }
}
