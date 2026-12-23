using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Domain;
namespace Kvn.Import;

/// JSON subscriptions: a document (or an array of documents) holding Xray outbounds or sing-box outbounds/endpoints. Service outbounds are
/// dropped silently, dependent ones (detour / proxySettings) and unsupported protocols with a reason.
public static partial class SubscriptionPayload
{
    static readonly HashSet<string> SkippedXray = new() { "freedom", "blackhole", "dns", "loopback" }, SkippedSingbox = new() { "direct", "block", "dns", "selector", "urltest", "url-test", "logical" };
    static readonly HashSet<string> SupportedXray = new() { "vless", "vmess", "trojan", "shadowsocks", "socks", "http", "hysteria", "wireguard" };
    static readonly HashSet<string> SupportedSingbox = new() { "vless", "vmess", "trojan", "shadowsocks", "socks", "http", "hysteria", "hysteria2", "tuic", "naive", "wireguard" };
    static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static string Low(JsonNode? n) => LinkParser.StrOr(n).Trim().ToLowerInvariant();
    static string Text(JsonNode? n) => LinkParser.StrOr(n).Trim();
    static bool ValidPort(JsonNode? n) { try { var v = LinkParser.IntOr(n, 0, "port"); return v is >= 1 and <= 65535; } catch (LinkParseException) { return false; } }

    static List<JsonObject> Candidates(JsonObject item)
    {
        var result = new List<JsonObject>(); var outbounds = item["outbounds"] as JsonArray; var endpoints = item["endpoints"] as JsonArray;
        if (outbounds != null || endpoints != null)
        {
            if (outbounds != null) result.AddRange(outbounds.OfType<JsonObject>().Select(o => (JsonObject)o.DeepClone()));
            if (endpoints != null) result.AddRange(endpoints.OfType<JsonObject>().Select(o => (JsonObject)o.DeepClone()));
            return result;
        }
        return item.ContainsKey("protocol") || item.ContainsKey("type") || NaiveKey.IsClientConfig(item) ? new() { (JsonObject)item.DeepClone() } : result;
    }

    /// The servers of one document with their names. A subscription of whole configs (one config for each server) calls the server in `remarks`, every outbound there has the tag «proxy»; several servers in one config are told apart by the tag.
    static IEnumerable<(JsonObject, string)> Named(JsonObject item)
    {
        var all = Candidates(item); var title = item["outbounds"] is JsonArray ? Text(item["remarks"]) : ""; int servers = title.Length == 0 ? 0 : all.Count(c => SkipReason(c).Length == 0);
        return all.Select(c => { var tag = Text(c["tag"]); return (c, title.Length == 0 ? tag : servers == 1 || tag.Length == 0 ? title : $"{title} · {tag}"); });
    }

    static string SkipReason(JsonObject c)
    {
        var protocol = Low(c["protocol"]); var nativeType = Low(c["type"]);
        if (SkippedXray.Contains(protocol) || SkippedSingbox.Contains(nativeType)) return "служебный outbound";
        if (LinkParser.Truthy(c["detour"])) return "зависимые sing-box outbounds с detour не импортируются";
        if (c["proxySettings"] is JsonObject ps && LinkParser.Truthy(ps["tag"])) return "зависимые Xray outbounds с proxySettings не импортируются";
        if (NaiveKey.IsClientConfig(c)) return "";
        if (protocol.Length == 0 && nativeType.Length == 0) return "нет protocol/type";
        if (protocol.Length > 0 && !SupportedXray.Contains(protocol)) return $"неподдерживаемый Xray protocol: {protocol}";
        if (nativeType.Length > 0 && !SupportedSingbox.Contains(nativeType)) return $"неподдерживаемый sing-box type: {nativeType}";
        return "";
    }

    static JsonObject First(JsonNode? list) => list is JsonArray a && a.Count > 0 && a[0] is JsonObject o ? o : new JsonObject();

    static string StructuralProblem(JsonObject c)
    {
        var protocol = Low(c["protocol"]); var nativeType = Low(c["type"]);
        if (NaiveKey.IsClientConfig(c)) return "";   // naive's own config.json: `NaiveKey` says what is wrong with it
        if (nativeType.Length > 0)
        {
            if (nativeType == "wireguard") return "";
            if (Text(c["server"]).Length == 0 || !(LinkParser.Truthy(c["server_port"]) || LinkParser.Truthy(c["server_ports"]))) return $"{nativeType} не содержит server/server_port";
            if (nativeType is "vless" or "vmess" or "tuic" && Text(c["uuid"]).Length == 0) return $"{nativeType} не содержит uuid";
            if (nativeType is "trojan" or "hysteria2" && Text(c["password"]).Length == 0) return $"{nativeType} не содержит password";
            if (nativeType == "shadowsocks" && !(Text(c["method"]).Length > 0 && Text(c["password"]).Length > 0)) return "shadowsocks не содержит method/password";
            return "";
        }
        if (c["settings"] is not JsonObject settings) return $"{protocol} не содержит settings";
        if (protocol is "vless" or "vmess")
        {
            var entry = First(settings["vnext"]); var user = First(entry["users"]);
            if (Text(entry["address"]).Length == 0 || !ValidPort(entry["port"])) return $"{protocol} не содержит адрес или порт";
            if (Text(user["id"]).Length == 0) return $"{protocol} не содержит id пользователя";
            return "";
        }
        if (protocol is "trojan" or "shadowsocks" or "socks" or "http")
        {
            var entry = First(settings["servers"]);
            if (Text(entry["address"]).Length == 0 || !ValidPort(entry["port"])) return $"{protocol} не содержит адрес или порт";
            if (protocol is "trojan" or "shadowsocks" && Text(entry["password"]).Length == 0) return $"{protocol} не содержит password";
            if (protocol == "shadowsocks" && Text(entry["method"]).Length == 0) return "shadowsocks не содержит method";
            return "";
        }
        if (protocol == "hysteria")
        {
            if (Text(settings["address"]).Length == 0 || !ValidPort(settings["port"])) return "hysteria не содержит адрес или порт";
            int version; try { version = LinkParser.IntOr(settings["version"], 0, "version"); } catch (LinkParseException) { version = 0; }
            return version != 2 ? "hysteria поддерживается только с version=2" : "";
        }
        if (protocol == "wireguard")
        {
            var peer = First(settings["peers"]);
            if (Text(settings["secretKey"]).Length == 0) return "wireguard не содержит secretKey";
            if (Text(peer["publicKey"]).Length == 0) return "wireguard peer не содержит publicKey";
            if (SplitEndpoint(Text(peer["endpoint"])) is null) return "wireguard peer не содержит корректный endpoint";
        }
        return "";
    }

    static (string host, int port)? SplitEndpoint(string value)
    {
        var u = UrlSplit.Parse("//" + value.Trim()); int? port; try { port = u.Port; } catch (FormatException) { return null; }
        return u.Hostname is { Length: > 0 } h && port is > 0 ? (h, port.Value) : null;
    }

    static (string, int)? JsonEndpoint(JsonObject c)
    {
        var protocol = Low(c["protocol"]); if (protocol.Length == 0 || c["settings"] is not JsonObject settings) return null;
        if (protocol is "vless" or "vmess") { var e = First(settings["vnext"]); return (LinkParser.StrOr(e["address"]), LinkParser.IntOr(e["port"], 0, "port")); }
        if (protocol is "trojan" or "shadowsocks" or "socks" or "http") { var e = First(settings["servers"]); return (LinkParser.StrOr(e["address"]), LinkParser.IntOr(e["port"], 0, "port")); }
        if (protocol == "hysteria") return (LinkParser.StrOr(settings["address"]), LinkParser.IntOr(settings["port"], 0, "port"));
        if (protocol == "wireguard") return SplitEndpoint(LinkParser.StrOr(First(settings["peers"])["endpoint"]));
        return null;
    }

    static (List<ImportedNode> nodes, List<string> warnings, int skipped) ParseJsonNodes(JsonNode payload)
    {
        var candidates = new List<(JsonObject Outbound, string Name)>();
        if (payload is JsonArray array) { foreach (var item in array.OfType<JsonObject>()) candidates.AddRange(Named(item)); }
        else if (payload is JsonObject obj) candidates.AddRange(Named(obj));
        else return (new(), new() { "Корень JSON должен быть объектом или массивом" }, 1);
        var nodes = new List<ImportedNode>(); var warnings = new List<string>(); int skipped = 0, index = 0;
        foreach (var (candidate, name) in candidates)
        {
            index++; var reason = SkipReason(candidate);
            if (reason.Length > 0) { skipped++; if (reason != "служебный outbound") warnings.Add($"JSON #{index}: {reason}"); continue; }
            XraySettings.ToStored(candidate);   // before the stored text is taken: a provider that changes the form does not turn a known server into a new one
            var structural = StructuralProblem(candidate);
            if (structural.Length > 0) { skipped++; warnings.Add($"JSON #{index}: {structural}"); continue; }
            try
            {
                var raw = candidate.ToJsonString(Compact); var node = LinkParser.ParseSingle(raw);
                var problem = NodeValidation.Problem(node); if (problem != null) throw new SubscriptionParseException(problem);
                if (name.Length > 0) node = node with { Name = name };
                if (node.Scheme != "naive" && !(node.Scheme == "hysteria2" && Low(candidate["protocol"]) == "hysteria")) node = node with { Link = raw };   // a converted Xray hysteria keeps its hy2:// link: the Hysteria core starts only from it (and naive from its own key line)
                if (JsonEndpoint(candidate) is var (server, port)) node = node with { Server = server, Port = port };
                nodes.Add(node);
            }
            catch (Exception e) when (e is not OperationCanceledException) { skipped++; warnings.Add($"JSON #{index}: {e.Message}"); continue; }
            if (nodes.Count > MaxNodes) throw new SubscriptionParseException($"Подписка содержит больше {MaxNodes} серверов");
        }
        return (nodes, warnings, skipped);
    }
}
