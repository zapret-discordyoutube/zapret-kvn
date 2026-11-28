using System.Text.RegularExpressions;
namespace Kvn.Import;

public sealed class NaiveKeyException(string message) : LinkParseException(message);

/// The NaiveProxy key line the VPN bot sells (port of `engines/naive/key.py`):
/// `naive+https://<client_id>:<secret>@<host>:<port>[?insecure-concurrency=<n>]#<name>`. The grammar belongs to the bot.
/// Messages never contain the secret.
public sealed record NaiveKey(string ClientId, string Secret, string Host, int Port, int Concurrency, string Name)
{
    public const string Scheme = "naive+https";
    public const int ConcurrencyMax = 99, ConcurrencyWarnAbove = 4;
    static readonly Regex ClientIdRe = new("^[A-Za-z0-9._-]{1,128}$", RegexOptions.Compiled), SecretRe = new("^[A-Za-z0-9_-]{22,128}$", RegexOptions.Compiled);
    // At least two labels, the last one starts with a letter (so an IP address never matches).
    static readonly Regex HostRe = new("^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z](?:[a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.Compiled);

    /// What the stock client dials: `https://<client_id>:<secret>@<host>:<port>` (no query, no name).
    public string ProxyUrl => $"https://{ClientId}:{Secret}@{Host}:{Port}";
    /// Values that must never reach a log.
    public string[] Secrets() => new[] { Secret, ClientId };
    public string ConcurrencyWarning => Concurrency > ConcurrencyWarnAbove
        ? $"В ключе NaiveProxy указано соединений: {Concurrency}. Разработчики naive не советуют больше {ConcurrencyWarnAbove}: так трафик легче заметить." : "";

    public static NaiveKey Parse(string? line)
    {
        var text = line ?? "";
        if (text.Any(char.IsWhiteSpace)) throw new NaiveKeyException("В ключе NaiveProxy не должно быть пробелов и переводов строки.");
        if (!text.StartsWith(Scheme + "://", StringComparison.Ordinal)) throw new NaiveKeyException("Ключ NaiveProxy начинается с naive+https://.");
        var parts = UrlSplit.Parse(text); int? port;
        try { port = parts.Port; } catch (FormatException) { throw new NaiveKeyException("В ключе NaiveProxy неверный порт."); }
        if (parts.Path is not ("" or "/")) throw new NaiveKeyException("В ключе NaiveProxy не должно быть пути.");
        // The host is read from the raw netloc: a strict check needs exactly what was written.
        var netloc = parts.Netloc;
        if (!netloc.Contains('@')) throw new NaiveKeyException("В ключе NaiveProxy нет client_id и secret.");
        int at = netloc.LastIndexOf('@'); var userinfo = netloc[..at]; var hostport = netloc[(at + 1)..];
        int colon = userinfo.IndexOf(':'); string clientId = colon < 0 ? userinfo : userinfo[..colon], secret = colon < 0 ? "" : userinfo[(colon + 1)..];
        if (colon < 0 || !ClientIdRe.IsMatch(clientId)) throw new NaiveKeyException("В ключе NaiveProxy неверный client_id.");
        if (!SecretRe.IsMatch(secret)) throw new NaiveKeyException("В ключе NaiveProxy неверный secret.");
        var host = hostport.Contains(':') ? hostport[..hostport.LastIndexOf(':')] : hostport;
        if (host.Length == 0 || host != host.ToLowerInvariant() || host.Length > 253 || !HostRe.IsMatch(host)) throw new NaiveKeyException("В ключе NaiveProxy адрес сервера должен быть доменным именем в нижнем регистре.");
        int p = port ?? 443;
        if (p < 1 || p > 65535) throw new NaiveKeyException("В ключе NaiveProxy порт вне диапазона 1-65535.");
        int concurrency = 1;
        if (parts.Query.Length > 0)
        {
            var pairs = parts.Query.Split('&');
            var kv = pairs[0].Split('=', 2);
            if (pairs.Length != 1 || kv[0] != "insecure-concurrency") throw new NaiveKeyException("В ключе NaiveProxy допустим только параметр insecure-concurrency.");
            var value = kv.Length > 1 ? kv[1] : "";
            if (value.Length == 0 || !value.All(char.IsAsciiDigit) || !int.TryParse(value, out concurrency) || concurrency < 1 || concurrency > ConcurrencyMax)
                throw new NaiveKeyException($"insecure-concurrency в ключе NaiveProxy должен быть от 1 до {ConcurrencyMax}.");
        }
        var name = parts.Fragment.Length > 0 ? UrlSplit.Unquote(parts.Fragment) : "";
        if (name.Trim().Length == 0 || name.Length > 200 || name.Any(c => c < 32 || c == 127)) throw new NaiveKeyException("В ключе NaiveProxy нет имени после #.");
        return new NaiveKey(clientId, secret, host, p, concurrency, name);
    }

    /// The stock client's config.json: a loopback SOCKS5 listener with credentials and the key's own proxy. The key's concurrency is never capped.
    public System.Text.Json.Nodes.JsonObject HelperConfig(int relayPort, string relayUsername, string relayPassword, string relayHost = "127.0.0.1")
    {
        var config = new System.Text.Json.Nodes.JsonObject { ["listen"] = $"socks://{relayUsername}:{relayPassword}@{relayHost}:{relayPort}", ["proxy"] = ProxyUrl };
        if (Concurrency > 1) config["insecure-concurrency"] = Concurrency;
        return config;
    }
}
