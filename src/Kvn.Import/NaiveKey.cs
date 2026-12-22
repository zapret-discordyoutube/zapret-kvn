using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Import;

public sealed class NaiveKeyException(string message) : LinkParseException(message);

/// A NaiveProxy server for the stock naive client (owner 2026-12-22: «полноценная поддержка naive»): every key that client can run, not only the bot's.
/// Three ways to write one: the link `naive+https://user:password@host[:port][?insecure-concurrency=n][#name]` (user and password may be percent-encoded),
/// naive's own `config.json` (its `proxy` field) and a sing-box outbound of `type: naive`. The bot's keys (`<client_id>:<secret>`) are the narrow case of the first.
/// What the client needs to connect but this app does not hand over (QUIC, a proxy chain, extra headers, another TLS name, an own certificate) is refused with its reason; a
/// parameter that changes nothing for the connection is ignored. `ClientId` and `Secret` are decoded; `ProxyUrl` and `ToLink` encode them again. Messages never contain the secret.
public sealed record NaiveKey(string ClientId, string Secret, string Host, int Port, int Concurrency, string Name)
{
    public const string Scheme = "naive+https";
    public const int ConcurrencyMax = 99, ConcurrencyWarnAbove = 4, DefaultPort = 443, CredentialMax = 512, NameMax = 200;
    const string QuicRefused = "Ключ NaiveProxy по QUIC (naive+quic://) не поддерживается: попросите у провайдера ключ naive+https://.";
    // At least two labels, the last one starts with a letter (so a broken IP address never passes for a name).
    static readonly Regex HostRe = new("^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z](?:[a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.Compiled);

    /// The host the way a URL writes it: an IPv6 address in brackets.
    public string UrlHost => Host.Contains(':') ? $"[{Host}]" : Host;
    string Credentials => $"{Uri.EscapeDataString(ClientId)}:{Uri.EscapeDataString(Secret)}";
    /// What the stock client dials: `https://user:password@host:port` (no query, no name). The client decodes the percent-encoding itself (measured 2026-12-22 with a real key).
    public string ProxyUrl => $"https://{Credentials}@{UrlHost}:{Port}";
    /// Values that must never reach a log, as they are and as the URL writes them.
    public string[] Secrets() => new[] { Secret, ClientId, Uri.EscapeDataString(Secret), Uri.EscapeDataString(ClientId) }.Distinct().ToArray();
    public string ConcurrencyWarning => Concurrency > ConcurrencyWarnAbove
        ? $"В ключе NaiveProxy указано соединений: {Concurrency}. Разработчики naive не советуют больше {ConcurrencyWarnAbove}: так трафик легче заметить." : "";
    /// The key as one line: what a server read from a JSON config is stored and shared as.
    public string ToLink() => $"{Scheme}://{Credentials}@{UrlHost}:{Port}" + (Concurrency > 1 ? $"?insecure-concurrency={Concurrency}" : "") + (Name.Length > 0 ? "#" + Uri.EscapeDataString(Name) : "");

    public static NaiveKey Parse(string? line)
    {
        var text = line ?? ""; int hash = text.IndexOf('#'); var address = hash < 0 ? text : text[..hash];
        if (address.Any(char.IsWhiteSpace) || text.Any(c => c is '\r' or '\n')) throw new NaiveKeyException("В ключе NaiveProxy не должно быть пробелов и переводов строки.");
        if (text.StartsWith("naive+quic://", StringComparison.OrdinalIgnoreCase)) throw new NaiveKeyException(QuicRefused);
        if (!text.StartsWith(Scheme + "://", StringComparison.OrdinalIgnoreCase)) throw new NaiveKeyException("Ключ NaiveProxy начинается с naive+https://.");
        var parts = UrlSplit.Parse(text); int? port;
        try { port = parts.Port; } catch (Exception e) when (e is FormatException or OverflowException) { throw new NaiveKeyException("В ключе NaiveProxy неверный порт."); }
        if (parts.Path is not ("" or "/")) throw new NaiveKeyException("В ключе NaiveProxy не должно быть пути.");
        if (parts.Username is not { } user) throw new NaiveKeyException("В ключе NaiveProxy нет имени и пароля.");
        int concurrency = 1; bool seen = false; var host = (parts.Hostname ?? "").TrimEnd('.');
        foreach (var (key, value) in UrlSplit.ParseQueryPairs(parts.Query))
            switch (key.ToLowerInvariant())
            {
                case "insecure-concurrency":
                    if (seen) throw new NaiveKeyException("В ключе NaiveProxy параметр insecure-concurrency указан дважды."); seen = true;
                    concurrency = ConcurrencyOf(value); break;
                case "extra-headers" when value.Trim().Length > 0: throw Unsupported("extra-headers");
                case "sni" or "peer" or "host" when value.Trim().Length > 0 && !SameHost(value, host): throw new NaiveKeyException("В ключе NaiveProxy другое имя TLS (sni): клиент naive берёт его только из адреса сервера.");
                case "insecure" or "allowinsecure" or "allow_insecure" when value.Trim().ToLowerInvariant() is "1" or "true": throw Unsupported(key);
            }
        return Of(UrlSplit.Unquote(user), UrlSplit.Unquote(parts.Password ?? ""), host, port ?? DefaultPort, concurrency, parts.Fragment.Length > 0 ? UrlSplit.Unquote(parts.Fragment) : "");
    }

    /// naive's own `config.json`: only its `proxy` and `insecure-concurrency` belong to the server; `listen`, `log` and the like are set by the app.
    public static bool IsClientConfig(JsonObject json) => json["proxy"] is JsonValue or JsonArray && !json.ContainsKey("type") && !json.ContainsKey("protocol") && !json.ContainsKey("outbounds");
    public static NaiveKey FromClientConfig(JsonObject json)
    {
        var proxy = (json["proxy"] is JsonArray { Count: 1 } one ? one[0]?.ToString() : json["proxy"] is JsonValue v ? v.ToString() : null)?.Trim() ?? "";
        if (proxy.Length == 0 || proxy.Contains(',')) throw new NaiveKeyException("В конфиге naive должен быть один сервер в поле proxy: цепочка из нескольких не поддерживается.");
        if (proxy.StartsWith("quic://", StringComparison.OrdinalIgnoreCase)) throw new NaiveKeyException(QuicRefused);
        if (!proxy.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new NaiveKeyException("В конфиге naive поле proxy должно начинаться с https://.");
        foreach (var name in new[] { "extra-headers", "host-resolver-rules" }) if (json[name] is { } n && n.ToString().Trim().Length > 0) throw Unsupported(name);
        var key = Parse("naive+" + proxy); return json["insecure-concurrency"] is { } c ? key with { Concurrency = ConcurrencyOf(c.ToString()) } : key;
    }

    /// A sing-box outbound of `type: naive`. sing-box is not the core of this protocol here: the fields go to the stock client.
    public static NaiveKey FromSingBox(JsonObject o)
    {
        var host = LinkParser.StrOr(o["server"]).Trim().ToLowerInvariant().TrimEnd('.');
        if (LinkParser.Truthy(o["quic"])) throw new NaiveKeyException(QuicRefused);
        if (LinkParser.Truthy(o["extra_headers"])) throw Unsupported("extra_headers");
        if (o["tls"] is JsonObject tls)
        {
            var name = LinkParser.StrOr(tls["server_name"]).Trim(); if (name.Length > 0 && !SameHost(name, host)) throw new NaiveKeyException("У сервера NaiveProxy другое имя TLS (server_name): клиент naive берёт его только из адреса сервера.");
            foreach (var field in new[] { "insecure", "certificate", "certificate_path", "certificate_public_key_sha256" }) if (LinkParser.Truthy(tls[field])) throw Unsupported("tls." + field);
        }
        int port = LinkParser.IntOr(o["server_port"], DefaultPort, "server_port");
        return Of(LinkParser.StrOr(o["username"]), LinkParser.StrOr(o["password"]), host, port, o["insecure_concurrency"] is { } c && c.ToString() is not ("0" or "") ? ConcurrencyOf(c.ToString()) : 1, LinkParser.StrOr(o["tag"]));
    }

    static NaiveKey Of(string user, string password, string host, int port, int concurrency, string name)
    {
        if (!Credential(user)) throw new NaiveKeyException("В ключе NaiveProxy неверное имя пользователя.");
        if (!Credential(password)) throw new NaiveKeyException("В ключе NaiveProxy нет пароля или он неверный.");
        if (!(IPAddress.TryParse(host, out var ip) ? ip.AddressFamily == AddressFamily.InterNetworkV6 || ip.ToString() == host : host.Length is > 0 and <= 253 && HostRe.IsMatch(host)))
            throw new NaiveKeyException("В ключе NaiveProxy неверный адрес сервера: нужно доменное имя или IP.");
        if (port is < 1 or > 65535) throw new NaiveKeyException("В ключе NaiveProxy порт вне диапазона 1-65535.");
        var shown = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim(); if (shown.Length > NameMax) shown = shown[..(char.IsHighSurrogate(shown[NameMax - 1]) ? NameMax - 1 : NameMax)];
        return new NaiveKey(user, password, ip is { AddressFamily: AddressFamily.InterNetworkV6 } ? ip.ToString() : host, port, concurrency, shown);   // Chromium writes an IPv6 address in its short form, and the MAP rule must match it
    }
    static bool Credential(string s) => s.Length is > 0 and <= CredentialMax && !s.Any(char.IsControl);
    static bool SameHost(string name, string host) => name.Trim().TrimEnd('.').Equals(host, StringComparison.OrdinalIgnoreCase);
    static int ConcurrencyOf(string value) => value.Length > 0 && value.All(char.IsAsciiDigit) && int.TryParse(value, out var n) && n is >= 1 and <= ConcurrencyMax ? n
        : throw new NaiveKeyException($"insecure-concurrency в ключе NaiveProxy должен быть от 1 до {ConcurrencyMax}.");
    static NaiveKeyException Unsupported(string field) => new($"В ключе NaiveProxy есть {field}: программа этого не поддерживает, а без него сервер может не работать.");

    /// The stock client's config.json: a loopback SOCKS5 listener with credentials and the key's own proxy. The key's concurrency is never capped.
    public JsonObject HelperConfig(int relayPort, string relayUsername, string relayPassword, string relayHost = "127.0.0.1")
    {
        var config = new JsonObject { ["listen"] = $"socks://{relayUsername}:{relayPassword}@{relayHost}:{relayPort}", ["proxy"] = ProxyUrl };
        if (Concurrency > 1) config["insecure-concurrency"] = Concurrency;
        return config;
    }
}
