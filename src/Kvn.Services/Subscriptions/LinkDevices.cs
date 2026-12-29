using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services;

/// The link of OUR OWN service: `https://<host>/<product>/v1/<public id>/<token>`, Mihomo `https://<host>/mihomo/v1/<token>/config.yaml` (vpnbot, docs/architecture/link-devices.md, final 2026-12-22). `Origin` is where its doors `/devices/v1/…` are: always the host of the link itself, so a link is never told to another host.
public sealed partial record OurLink(string Origin, string Product)
{
    [GeneratedRegex("^/(?:(vless|hysteria2|naive)/v1/[A-Za-z0-9_-]{4,128}/[A-Za-z0-9_-]{16,256}|(mihomo)/v1/[A-Za-z0-9_-]{16,256}/config\\.yaml)/?$")] private static partial Regex Shape();
    public static OurLink? Of(string? url) => Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) && u.Scheme == "https" && u.UserInfo.Length == 0 && Shape().Match(u.AbsolutePath) is { Success: true } m ? new OurLink(u.GetLeftPart(UriPartial.Authority), m.Groups[1].Value + m.Groups[2].Value) : null;
}

/// One working link of the person, as the service names it.
public sealed record DeviceLink(string Product, int Slot, string Url);

public enum DevicesReply
{
    /// 200: the links are in the answer.
    Ok,
    /// 401 `revoked`: the person took this device off in the bot (or it did not ask for 90 days). It must not bind itself again.
    Refused,
    /// 401 `unknown`: the service has forgotten this key. The device may bind itself again.
    Unknown,
    /// 403: the person's access ended.
    AccessLost,
    /// No answer, 409 (thirty devices already), 503 or anything the contract does not name: the stored link goes on, the next refresh asks again.
    Later,
}
public sealed record DevicesAnswer(DevicesReply Reply, IReadOnlyList<DeviceLink> Links, string Credential = "", TimeSpan? RetryAfter = null)
{ public static readonly DevicesAnswer Nothing = new(DevicesReply.Later, Array.Empty<DeviceLink>()); }

/// The subscription link follows the bot (owner 2026-12-21: «чтобы само KVN тоже обновляло все подписки, без участия человека», «речь ТОЛЬКО о наших подписках!»). A person who changes the link in the bot left the app with an address that answers 404.
/// Now the app is bound to the person once, by the link that works at that moment, gets a credential of its own and asks for the working links before every refresh. The rules, without the network; the exact doors are in `docs/design/link-devices.md`.
public static class LinkDevices
{
    /// The switch of the whole feature: false = nothing is sent and nothing is replaced. On since the doors of the service are public (2026-12-26).
    public static bool Live { get; set; } = true;

    public const string BindAgain = "Ссылка больше не действует, а это устройство отвязано. Откройте бота или личный кабинет, скопируйте новую ссылку и добавьте подписку заново";
    public const string AccessEnded = "Подписка закончилась. Продлите её в боте или личном кабинете";

    static readonly Regex Credential = new("^[A-Za-z0-9_-]{43}$", RegexOptions.Compiled);

    public static DevicesAnswer Parse(int status, string body, TimeSpan? retryAfter = null)
    {
        if (status == 401) return Reason(body) switch { "revoked" => new(DevicesReply.Refused, Array.Empty<DeviceLink>()), "unknown" => new(DevicesReply.Unknown, Array.Empty<DeviceLink>()), _ => DevicesAnswer.Nothing };   // another 401 is not a word about this device: a login page on the way, a link that is not current
        if (status == 403) return Reason(body) == "access_lost" ? new(DevicesReply.AccessLost, Array.Empty<DeviceLink>()) : DevicesAnswer.Nothing;   // another 403 is a filter on the way, not the service's word
        if (status == 409) return DevicesAnswer.Nothing with { RetryAfter = TimeSpan.FromHours(6) };   // the person has thirty devices: the app works on without a binding and does not knock at every refresh
        if (status != 200) return DevicesAnswer.Nothing with { RetryAfter = retryAfter };
        if (Read(body) is not { } o || o["schema"]?.GetValueKind() != JsonValueKind.Number || o["schema"]!.ToString() != "1") return DevicesAnswer.Nothing;
        var links = (o["links"] as JsonArray ?? new()).OfType<JsonObject>().Select(l => (Product: Text(l["product"]), Url: Text(l["url"]), Slot: l["slot"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0))
            .Where(l => OurLink.Of(l.Url)?.Product == l.Product).Select(l => new DeviceLink(l.Product, l.Slot, l.Url)).ToList();
        var credential = Text(o["credential"]); return new(DevicesReply.Ok, links, Credential.IsMatch(credential) ? credential : "");
    }
    static string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static JsonObject? Read(string body) { try { return JsonNode.Parse(body) as JsonObject; } catch (JsonException) { return null; } }
    static string Reason(string body) => Text(Read(body)?["reason"]);

    /// Which of the person's links this subscription is now. The link the app already has wins; otherwise the same product and the slot it had; when no slot is known, the only link of that product. Null = the stored link stays: a slot or a product that is not in the answer is not a removal (the service cannot name some old links).
    public static DeviceLink? Choose(string current, int? slot, IReadOnlyList<DeviceLink> links)
    {
        if (OurLink.Of(current) is not { } our) return null;
        if (links.FirstOrDefault(l => SameLink(l.Url, current)) is { } same) return same;
        var product = links.Where(l => l.Product == our.Product).ToList();
        return slot is { } s ? product.FirstOrDefault(l => l.Slot == s) : product.Count == 1 ? product[0] : null;
    }
    /// The link without the name of the profile after «#».
    public static string Bare(string url) => url.Split('#')[0].Trim().TrimEnd('/');
    /// One link of the person, whatever name of the service stands in it: the names change when they are blocked (2026-12-29), which is no change of the link.
    public static bool SameLink(string a, string b) => string.Equals(Bare(a), Bare(b), StringComparison.Ordinal) || OurLink.Of(Bare(a)) is not null && OurLink.Of(Bare(b)) is not null && new Uri(Bare(a)).AbsolutePath == new Uri(Bare(b)).AbsolutePath;

    /// The mark of the link a refusal belongs to: a device the person took off must not bind itself again by the same link. A link the person pastes later is another one.
    public static string MarkOf(string url) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Bare(url)))).ToLowerInvariant()[..16];
}

/// The two doors. Only the link itself, the platform and the credential go out: no install id, no KVN code, no device model.
public sealed class LinkDevicesClient(SubscriptionHttp http)
{
    readonly Dictionary<string, DateTime> _pausedUntil = new(); readonly object _gate = new();

    /// The link must be the one that has just answered: a working link is the proof that the device is the person's. `origin`: the name that answered.
    public Task<DevicesAnswer> BindAsync(string link, int proxyPort, CancellationToken ct, string? origin = null) => OurLink.Of(link) is not { } our ? Task.FromResult(DevicesAnswer.Nothing)
        : SendAsync(HttpMethod.Post, (origin ?? our.Origin) + "/devices/v1/bind", "", new JsonObject { ["schema"] = 1, ["link"] = LinkDevices.Bare(link), ["platform"] = "windows" }.ToJsonString(), proxyPort, ct);

    public Task<DevicesAnswer> LinksAsync(string origin, string credential, int proxyPort, CancellationToken ct) => SendAsync(HttpMethod.Get, origin + "/devices/v1/links", credential, null, proxyPort, ct);

    /// Under every name of the service, the one to ask first first (`SpareNames.RaceAsync`).
    public async Task<DevicesAnswer> LinksAsync(IReadOnlyList<string> origins, string credential, int proxyPort, CancellationToken ct)
    {
        try { return (await SpareNames.RaceAsync(origins, async (origin, token) => { var answer = await LinksAsync(origin, credential, proxyPort, token); return answer.Reply != DevicesReply.Later || origins.Count == 1 ? answer : throw new TimeoutException(); }, _ => false, ct)).Value; }
        catch (TimeoutException) { return DevicesAnswer.Nothing; }
    }

    async Task<DevicesAnswer> SendAsync(HttpMethod method, string url, string credential, string? json, int proxyPort, CancellationToken ct)
    {
        var door = method + url + LinkDevices.MarkOf(credential + json); lock (_gate) if (_pausedUntil.TryGetValue(door, out var until) && until > DateTime.UtcNow) return DevicesAnswer.Nothing;
        var reply = await http.OwnServiceAsync(method, url, credential, json, proxyPort, ct); if (reply is not { } r) return DevicesAnswer.Nothing;
        var answer = LinkDevices.Parse(r.Status, r.Body, r.RetryAfter);
        if (answer.RetryAfter is { } pause) lock (_gate) _pausedUntil[door] = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Clamp(pause.TotalSeconds, 1, 6 * 3600));
        return answer;
    }
}
