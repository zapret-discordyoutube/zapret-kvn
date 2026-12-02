using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Routing;

/// The native sing-box JSON the routing pages edit (port of `singbox_config/document.py`, the parts the app needs). The document is the parsed active config itself, a plain object in
/// file order. Editors change it in place, so keys the GUI does not know about stay untouched, and serialisation writes the same native JSON back: no intermediate model, no routing policy
/// of the application's own.
public static class RouteDocument
{
    public const string ProxyTag = "proxy", DirectTag = "direct", BootstrapDnsTag = "bootstrap-dns";
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" };   // LF whatever the platform: the file is read by people and by Python alike
    public static readonly string[] ReservedTagPrefixes = { "__app_", "node_" };
    static readonly HashSet<string> AppProxyInboundTypes = new() { "socks", "http", "mixed" };

    /// `(document, "")` or `(null, error)` for editor text.
    public static (JsonObject? Document, string Error) Parse(string text)
    {
        try
        {
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            return node is JsonObject o ? (o, "") : (null, "Корень конфига sing-box должен быть JSON-объектом.");
        }
        catch (JsonException e) { return (null, $"Строка {(e.LineNumber ?? 0) + 1}, столбец {(e.BytePositionInLine ?? 0) + 1}: {e.Message.Split(" Path:")[0]}"); }
    }

    /// Indented with two spaces, non-ASCII kept, a trailing newline.
    public static string Dump(JsonObject document) => document.ToJsonString(Pretty) + "\n";

    /// The live list for `outbounds` or `("dns", "servers")`; empty when absent.
    public static JsonArray SectionItems(JsonObject document, params string[] path)
    {
        JsonNode? node = document; foreach (var key in path) { if (node is not JsonObject o) return new JsonArray(); node = o[key]; }
        return node as JsonArray ?? new JsonArray();
    }

    public static JsonArray EnsureSectionItems(JsonObject document, params string[] path)
    {
        var node = document; for (int i = 0; i < path.Length - 1; i++) { if (node[path[i]] is not JsonObject child) { child = new JsonObject(); node[path[i]] = child; } node = child; }
        if (node[path[^1]] is not JsonArray items) { items = new JsonArray(); node[path[^1]] = items; } return items;
    }

    public static JsonObject EnsureObject(JsonObject document, string key) { if (document[key] is not JsonObject o) { o = new JsonObject(); document[key] = o; } return o; }

    /// Tags declared in the document for a kind: outbound, inbound, dns_server, rule_set, ...
    public static List<string> Tags(JsonObject document, string kind)
    {
        var sections = kind switch { "outbound" => new[] { new[] { "outbounds" }, new[] { "endpoints" } }, "inbound" => new[] { new[] { "inbounds" } }, "dns_server" => new[] { new[] { "dns", "servers" } }, "rule_set" => new[] { new[] { "route", "rule_set" } }, _ => Array.Empty<string[]>() };
        var result = new List<string>();
        foreach (var section in sections) foreach (var item in SectionItems(document, section)) { if (item is not JsonObject o) continue; foreach (var tag in o["tag"] is JsonArray ta ? ta.Select(x => x?.ToString()) : new[] { o["tag"]?.ToString() }) if (!string.IsNullOrEmpty(tag) && !result.Contains(tag)) result.Add(tag); }
        return result;
    }

    /// Why the application needs a tag at launch ("" = it does not): the item may not be deleted or renamed.
    public static string LaunchRequired(string section, string tag) => (section, tag) switch
    {
        ("outbounds", DirectTag) => "Нужен приложению: при запуске сюда направляются служебные маршруты (адрес выбранного сервера, Hysteria, тест скорости, пул серверов).",
        ("dns.servers", BootstrapDnsTag) => "Нужен приложению: этим DNS при запуске разрешается доменное имя выбранного сервера.",
        _ => "",
    };

    /// What the application does with an item at launch, if anything (said to the person next to the item).
    public static string AppOwnedNote(string section, JsonObject item)
    {
        var kind = item["type"]?.ToString(); var tag = item["tag"]?.ToString();
        if (section == "outbounds" && tag == ProxyTag) return "Сюда при запуске подставляется выбранный сервер. Тип и параметры этого outbound задаёт приложение.";
        if (section == "inbounds" && kind is not null && AppProxyInboundTypes.Contains(kind)) return "Входящие socks/http/mixed приложение удаляет при запуске и само открывает порты системного прокси.";
        if (section == "inbounds" && kind == "tun") return "Используется в режиме TUN. Имя интерфейса при запуске заменяется уникальным; в режиме системного прокси TUN отключается.";
        if (section == "outbounds" && tag == DirectTag) return "Нужен приложению: при запуске сюда направляются служебные маршруты (адрес выбранного сервера, Hysteria, тест скорости, пул серверов). Не удаляйте и не переименовывайте его.";
        if (section == "dns.servers" && tag == BootstrapDnsTag) return "Нужен приложению: этим DNS при запуске разрешается доменное имя выбранного сервера. Не удаляйте и не переименовывайте его.";
        if (tag is not null && ReservedTagPrefixes.Any(p => tag.StartsWith(p, StringComparison.Ordinal))) return "Тег зарезервирован приложением и может быть перезаписан при запуске.";
        return "";
    }

    /// Top-level sections where the document differs from the stock template.
    public static List<string> DifferingSections(JsonObject document, JsonObject? stock)
    {
        if (stock is null) return new();
        var keys = document.Select(kv => kv.Key).Concat(stock.Select(kv => kv.Key).Where(k => !document.ContainsKey(k)));
        return keys.Where(k => !JsonNode.DeepEquals(document[k], stock[k])).ToList();
    }
}
