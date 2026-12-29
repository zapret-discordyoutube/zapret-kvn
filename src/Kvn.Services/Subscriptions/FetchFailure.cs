using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.RegularExpressions;
namespace Kvn.Services;

/// The server answered, but the answer is not a usable body. A real HTTP response is authoritative for this URL and identical on every network
/// path, so it is terminal: the VPN proxy is never tried after the server has answered directly (a definitive 404 must not be masked by a
/// transport error of the second route).
public class SubscriptionServerResponseException(string message, int? status = null) : SubscriptionFetchException(message)
{
    public int? Status { get; } = status; public bool ViaProxy { get; set; }
}

/// Our own service said that the access ended: 403 with `X-VPnBot-Outcome: access_lost` (agreed 2026-12-26), or a good status with it: other clients get a list of dead rows that way, and it must never replace the servers here. A plain word, not an error (owner 2026-12-26 01:03); the servers, the choice and the favourites stay. `Renew` is the payment in the bot, `RenewWeb` the cabinet for a PC
/// without Telegram: the service may name both (`X-VPnBot-Renew`, `X-VPnBot-Renew-Web`), only https is taken. Same rules as Android `SubscriptionSourceStore.noteEnded`.
public sealed class SubscriptionEndedException(string renew = "", string renewWeb = "") : SubscriptionServerResponseException(LinkDevices.AccessEnded, 403)
{
    /// The label says only which program the person came from. The web page opens without a login (the tariffs page of the cabinet did not).
    public const string Bot = "https://telegram.me/zapretvpns_bot?start=renew_kvn_windows", Cabinet = "https://lk.zapret.moe/bot/renew_kvn_windows";
    public string Renew { get; } = Page(renew, Bot); public string RenewWeb { get; } = Page(renewWeb, Cabinet);
    /// The names of the service may stand in this answer too (`SpareNames`, a move).
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
    static string Page(string raw, string spare) => raw.Trim() is { Length: > 0 and <= 300 } url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(url, UriKind.Absolute, out _) ? url : spare;

    /// null = another answer. The entrance of the service may take the word off the reply, the page of the payment stays: a 403 that names it says the same.
    public static SubscriptionEndedException? Of(int status, IReadOnlyDictionary<string, string> headers) =>
        status is 403 or (>= 200 and < 300) && string.Equals(headers.GetValueOrDefault("x-vpnbot-outcome", ""), "access_lost", StringComparison.OrdinalIgnoreCase)
        || status == 403 && (headers.GetValueOrDefault("x-vpnbot-renew", "") + headers.GetValueOrDefault("x-vpnbot-renew-web", "")).Trim().Length > 0 ? new(headers.GetValueOrDefault("x-vpnbot-renew", ""), headers.GetValueOrDefault("x-vpnbot-renew-web", "")) { Headers = headers } : null;
}

/// A route that got no answer from the server, in plain words.
public sealed record RouteFailure(bool ViaProxy, string Reason, string Kind = "unreachable");

/// No tried route got an answer. `TunnelUntried`: the route through the VPN was allowed but did not exist (the VPN is not connected), so this
/// refusal is not final: the subscription is retried through the tunnel as soon as there is one.
public sealed class SubscriptionUnreachableException(IReadOnlyList<RouteFailure> failures, bool tunnelUntried, string host = "", int port = 443) : SubscriptionFetchException(Describe(failures, tunnelUntried))
{
    /// Why the bypass route (DoH + split TLS) did not work either; empty when it was not tried. The text of the exception itself is unchanged (parity with the Python app).
    public string BypassFailure { get; set; } = "";
    public IReadOnlyList<RouteFailure> Failures { get; } = failures; public bool TunnelUntried { get; } = tunnelUntried; public string Host { get; } = host; public int Port { get; } = port;
    static string Route(bool viaProxy) => viaProxy ? "через VPN" : "напрямую";
    static string Describe(IReadOnlyList<RouteFailure> failures, bool tunnelUntried)
    {
        var text = failures.Count == 1 ? $"Не удалось загрузить подписку {Route(failures[0].ViaProxy)}: {failures[0].Reason}"
            : $"Не удалось загрузить подписку ни напрямую, ни через VPN: {string.Join("; ", failures.Select(f => $"{Route(f.ViaProxy)} — {f.Reason}"))}";
        return tunnelUntried ? text + ". VPN не был подключён, через VPN не пробовали" : text;
    }
}

/// Port of `network/fetch_failure.py` and of the HTTP half of `importer/subscription_http.py`: what happened, said in plain words
/// (the technical text stays in the log).
public static class FetchFailure
{
    public const string SlowTransfer = "сервер отдаёт ответ слишком медленно — похоже на ограничение скорости";
    public const string CleartextDirectError = "Подписка по http:// идёт открытым текстом: напрямую провайдер увидел бы весь список серверов. Такая подписка обновляется только через подключённый VPN — подключитесь или попросите у провайдера ссылку https://";

    public static string NoAnswer(double waitedSeconds) => $"сервер не ответил за {Math.Max(1, (int)Math.Round(waitedSeconds, MidpointRounding.ToEven))} с";

    /// A phrase for a refusal without a server answer; `waited` is how long the route waited.
    public static string DescribeTransport(Exception error, double waitedSeconds)
    {
        for (var e = error; e is not null; e = e.InnerException)
        {
            if (e is SlowTransferException) return SlowTransfer;
            if (e is SocketException s) return s.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData => "не удалось узнать адрес сервера (DNS)",
                SocketError.ConnectionRefused => "сервер отклонил подключение",
                SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown or SocketError.Disconnecting => "соединение оборвалось — похоже на блокировку",
                SocketError.TimedOut => NoAnswer(waitedSeconds),
                SocketError.AccessDenied => "доступ в сеть запрещён брандмауэром или антивирусом",
                SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.NetworkDown => "нет доступа к сети",
                _ => $"сетевая ошибка ({s.SocketErrorCode})",
            };
            if (e is AuthenticationException a) return a.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase) || a.Message.Contains("сертификат", StringComparison.OrdinalIgnoreCase)
                ? "сертификат сервера не прошёл проверку" : "сбой защищённого соединения (TLS) — похоже на блокировку";
            if (e is TimeoutException or TaskCanceledException or OperationCanceledException) return NoAnswer(waitedSeconds);
        }
        if (error is HttpRequestException h && h.Message.Contains("proxy", StringComparison.OrdinalIgnoreCase)) return "VPN не пропустил запрос к серверу";
        if (error is IOException) return "соединение оборвалось — похоже на блокировку";
        var text = (error.InnerException?.Message ?? error.Message).Trim();
        return $"сетевая ошибка ({(text.Length > 0 ? text : error.GetType().Name)})";
    }

    /// The short transport word for an error report: timeout, dns, tls, refused, reset, unreachable.
    public static string KindOf(Exception error)
    {
        for (var e = error; e is not null; e = e.InnerException)
        {
            if (e is SocketException s) return s.SocketErrorCode switch { SocketError.HostNotFound or SocketError.TryAgain => "dns", SocketError.ConnectionRefused => "refused", SocketError.ConnectionReset or SocketError.ConnectionAborted => "reset", SocketError.TimedOut => "timeout", _ => "unreachable" };
            if (e is AuthenticationException) return "tls";
            if (e is TimeoutException or TaskCanceledException) return "timeout";
        }
        return "unreachable";
    }

    /// Why the server refused (panels with a device limit answer a plain 404 and give the reason in a header).
    public static string DescribeHttp(int status, IReadOnlyDictionary<string, string> headers)
    {
        if (headers.ContainsKey("x-hwid-not-supported")) return "Провайдер требует идентификатор устройства (HWID). Включите отправку HWID в настройках подписки";
        if (headers.ContainsKey("x-hwid-max-devices-reached") || headers.ContainsKey("x-hwid-limit")) return "Достигнут лимит устройств подписки. Отвяжите лишнее устройство в личном кабинете или у провайдера";
        if (status == 403)
        {
            if (headers.ContainsKey("cf-ray") || headers.ContainsKey("cf-mitigated")) return "Защита сайта провайдера отклонила запрос (HTTP 403). Подключите VPN и выберите «Обновить только через VPN» в меню подписки";
            return "Провайдер отклонил запрос клиента (HTTP 403). Смените профиль клиента или User-Agent в настройках подписки";
        }
        return $"HTTP {status}";
    }

    /// `blame_for_http`: who is at fault for an answer with a code. The server answered, so the network is not.
    public static (bool Refused, string Phrase) BlameHttp(int? status, string text = "")
    {
        var lowered = (text ?? "").ToLowerInvariant();
        if (status is 401 or 403 || lowered.Contains("hwid") || lowered.Contains("лимит устройств") || lowered.Contains("идентификатор устройства")) return (true, "сервер подписки ответил отказом клиенту");
        if (status is 404 or 410) return (false, "сервер подписки (бот) не знает эту ссылку: она недействительна или подписка удалена");
        if (status == 429) return (false, "сервер подписки (бот) ограничил частоту запросов");
        if (status is >= 500) return (false, "сервер подписки (бот) сломан или перегружен");
        return (false, "сервер подписки ответил, но тело не подошло");
    }

    public static string AnsweredMessage(SubscriptionServerResponseException answer)
    {
        var (refused, phrase) = BlameHttp(answer.Status, answer.Message);
        var who = refused ? "сервер подписки отказал приложению (бан клиента)" : "сервер подписки (бот)";
        return $"Не удалось загрузить подписку. Виноват: {who}. {char.ToUpperInvariant(phrase[0])}{phrase[1..]}. Ответ сервера: {answer.Message}";
    }

    /// Error text safe to show and to log: the address of the subscription never appears.
    public static string Sanitize(string text)
    {
        text = Regex.Replace(string.IsNullOrEmpty(text) ? "error" : text, @"https?://[^\s'""]+", "<URL скрыт>");
        return text.Length > 500 ? text[..500] : text;
    }
}

public sealed class SlowTransferException() : TimeoutException(FetchFailure.SlowTransfer);
