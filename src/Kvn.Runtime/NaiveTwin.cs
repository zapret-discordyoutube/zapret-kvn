using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// Two places for the naive client behind the `proxy` outbound of a NaiveProxy line. The second one is empty until the running client stops answering new requests while an old download still goes (2026-12-27): naive keeps every
/// request in one connection to the server, so new requests need another client. The selector moves the new connections there and leaves the open ones where they began.
public static class NaiveTwin
{
    public static readonly string[] Tags = { "proxy-naive-1", "proxy-naive-2" };

    /// Turns `proxy` of the plan's front into a selector over two loopback ports; false = the front is not the one the planner makes (a control port is needed for the selector), nothing is changed.
    public static bool Apply(JsonObject plan, int secondPort)
    {
        if ((plan["clash_api_port"] as JsonValue)?.TryGetValue<int>(out var clash) != true || clash <= 0 || plan["singbox_config"]?["outbounds"] is not JsonArray outbounds) return false;
        int at = -1; for (int i = 0; i < outbounds.Count; i++) if (outbounds[i] is JsonObject o && o["tag"]?.ToString() == "proxy" && o["type"]?.ToString() == "socks") at = i;
        if (at < 0) return false;
        var first = (JsonObject)outbounds[at]!.DeepClone(); first["tag"] = Tags[0]; var second = (JsonObject)first.DeepClone(); second["tag"] = Tags[1]; second["server_port"] = secondPort;
        outbounds[at] = new JsonObject { ["type"] = "selector", ["tag"] = "proxy", ["outbounds"] = new JsonArray(Tags[0], Tags[1]), ["default"] = Tags[0], ["interrupt_exist_connections"] = true };
        outbounds.Add(first); outbounds.Add(second); return true;
    }

    /// The helper part of the plan for the client in the other place: the same key and login, another port.
    public static JsonObject Helper(JsonObject sidecar, int port)
    {
        var other = (JsonObject)sidecar.DeepClone(); int was = sidecar["relay_port"]!.GetValue<int>(); other["relay_port"] = port;
        Listen((JsonObject)other["config"]!, was, port); return other;
    }

    /// The helper part of the plan for ANOTHER server: its own key, the login and the port the running front knows.
    public static JsonObject OfServer(JsonObject running, Kvn.Import.NaiveKey key, JsonNode? context)
    {
        int port = running["relay_port"]!.GetValue<int>(); string user = running["relay_username"]!.ToString(), password = running["relay_password"]!.ToString();
        return new JsonObject { ["relay_port"] = port, ["relay_username"] = user, ["relay_password"] = password, ["config"] = key.HelperConfig(port, user, password), ["context"] = context?.DeepClone(), ["server_host"] = key.Host, ["secrets"] = new JsonArray(key.Secrets().Select(s => (JsonNode?)s).ToArray()) };
    }

    /// The same client on another loopback port.
    public static void Listen(JsonObject config, int was, int port)
    {
        var listen = config["listen"]!.ToString(); if (!listen.EndsWith(":" + was)) throw new InvalidOperationException("listen of the naive helper has another form"); config["listen"] = listen[..^was.ToString().Length] + port;
    }
}
