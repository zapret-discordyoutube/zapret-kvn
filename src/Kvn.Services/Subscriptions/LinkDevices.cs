using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services;

/// The link of OUR OWN service: `https://<host>/<product>/v1/<public id>/<token>` (vpnbot, note link-devices 2026-12-21). `Origin` is where its doors `/devices/v1/…` are: always the host of the link itself, so a link is never told to another host.
public sealed partial record OurLink(string Origin, string Product)
{
    [GeneratedRegex("^/(vless|mihomo|hysteria2|naive)/v1/[A-Za-z0-9_-]{4,128}/[A-Za-z0-9_-]{16,256}/?$")] private static partial Regex Shape();
    public static OurLink? Of(string? url) => Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) && u.Scheme == "https" && u.UserInfo.Length == 0 && Shape().Match(u.AbsolutePath) is { Success: true } m ? new OurLink(u.GetLeftPart(UriPartial.Authority), m.Groups[1].Value) : null;
}

/// One working link of the person, as the service names it.
public sealed record DeviceLink(string Product, int Slot, string Url);

public enum DevicesReply
{
    /// 200: the links are in the answer.
    Ok,
    /// 401: the service does not know this device any more (the person took it off in the bot, or it is older than 90 days without a call).
    Refused,
    /// 403: the person's access ended.
    AccessLost,
    /// No answer, 429, 503 or anything the contract does not name: the stored link goes on, the next refresh asks again.
    Later,
}
public sealed record DevicesAnswer(DevicesReply Reply, IReadOnlyList<DeviceLink> Links, string Credential = "", TimeSpan? RetryAfter = null)
{ public static readonly DevicesAnswer Nothing = new(DevicesReply.Later, Array.Empty<DeviceLink>()); }

/// The subscription link follows the bot (owner 2026-12-21: «чтобы само KVN тоже обновляло все подписки, без участия человека», «речь ТОЛЬКО о наших подписках!»). A person who changes the link in the bot left the app with an address that answers 404.
/// Now the app is bound to the person once, by the link that works at that moment, gets a credential of its own and asks for the working links before every refresh. The rules, without the network; the exact doors are in `docs/design/link-devices.md`.
public static class LinkDevices
{
    /// The service opens the doors on 2026-12-30 (D2); until then nothing is sent and nothing is replaced.
    public static bool Live { get; set; }

    public const string BindAgain = "Ссылка больше не действует, а это устройство отвязано. Откройте бота или личный кабинет, скопируйте новую ссылку и добавьте подписку заново";
    public const string AccessEnded = "Подписка закончилась. Продлите её в боте или личном кабинете";

    static readonly Regex Credential = new("^[A-Za-z0-9_-]{43}$", RegexOptions.Compiled);

    public static DevicesAnswer Parse(int status, string body, TimeSpan? retryAfter = null)
    {
        if (status == 401) return new(DevicesReply.Refused, Array.Empty<DeviceLink>());
        if (status == 403) return Reason(body) == "access_lost" ? new(DevicesReply.AccessLost, Array.Empty<DeviceLink>()) : DevicesAnswer.Nothing;   // another 403 is a filter on the way, not the service's word
        if (status != 200) return DevicesAnswer.Nothing with { RetryAfter = retryAfter };
        if (Read(body) is not { } o || o["schema"]?.GetValueKind() != JsonValueKind.Number || o["schema"]!.ToString() != "1") return DevicesAnswer.Nothing;
        var links = (o["links"] as JsonArray ?? new()).OfType<JsonObject>().Select(l => (Product: Text(l["product"]), Url: Text(l["url"]), Slot: l["slot"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0))
            .Where(l => OurLink.Of(l.Url)?.Product == l.Product).Select(l => new DeviceLink(l.Product, l.Slot, l.Url)).ToList();
        var credential = Text(o["credential"]); return new(DevicesReply.Ok, links, Credential.IsMatch(credential) ? credential : "");
    }
    static string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static JsonObject? Read(string body) { try { return JsonNode.Parse(body) as JsonObject; } catch (JsonException) { return null; } }
    static string Reason(string body) => Text(Read(body)?["reason"]);

    /// Which of the person's links this subscription is now. The link the app already has wins; otherwise the same product and the slot it had; otherwise the only link of that product. Several and no slot known: null, nothing is guessed.
    public static DeviceLink? Choose(string current, int? slot, IReadOnlyList<DeviceLink> links)
    {
        if (OurLink.Of(current) is not { } our) return null;
        if (links.FirstOrDefault(l => SameLink(l.Url, current)) is { } same) return same;
        var product = links.Where(l => l.Product == our.Product).ToList();
        return slot is { } s && product.FirstOrDefault(l => l.Slot == s) is { } bySlot ? bySlot : product.Count == 1 ? product[0] : null;
    }
    public static bool SameLink(string a, string b) => string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.Ordinal);

    /// The mark of the link a refusal belongs to: a device the person took off must not bind itself again by the same link. A link the person pastes later is another one.
    public static string MarkOf(string url) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url.Trim().TrimEnd('/')))).ToLowerInvariant()[..16];
}

/// The two doors. Only the link itself, the platform and the credential go out: no install id, no KVN code, no device model.
public sealed class LinkDevicesClient(SubscriptionHttp http)
{
    readonly Dictionary<string, DateTime> _pausedUntil = new(); readonly object _gate = new();

    /// The link must be the one that has just answered: a working link is the proof that the device is the person's.
    public Task<DevicesAnswer> BindAsync(string link, int proxyPort, CancellationToken ct) => OurLink.Of(link) is not { } our ? Task.FromResult(DevicesAnswer.Nothing)
        : SendAsync(HttpMethod.Post, our.Origin + "/devices/v1/bind", "", new JsonObject { ["schema"] = 1, ["link"] = link.Trim(), ["platform"] = "windows" }.ToJsonString(), proxyPort, ct);

    public Task<DevicesAnswer> LinksAsync(string origin, string credential, int proxyPort, CancellationToken ct) => SendAsync(HttpMethod.Get, origin + "/devices/v1/links", credential, null, proxyPort, ct);

    async Task<DevicesAnswer> SendAsync(HttpMethod method, string url, string credential, string? json, int proxyPort, CancellationToken ct)
    {
        var door = method + url + LinkDevices.MarkOf(credential); lock (_gate) if (_pausedUntil.TryGetValue(door, out var until) && until > DateTime.UtcNow) return DevicesAnswer.Nothing;
        var reply = await http.OwnServiceAsync(method, url, credential, json, proxyPort, ct); if (reply is not { } r) return DevicesAnswer.Nothing;
        var answer = LinkDevices.Parse(r.Status, r.Body, r.RetryAfter);
        if (answer.RetryAfter is { } pause) lock (_gate) _pausedUntil[door] = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Clamp(pause.TotalSeconds, 1, 6 * 3600));
        return answer;
    }
}
