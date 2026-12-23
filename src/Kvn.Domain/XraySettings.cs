using System.Text.Json.Nodes;
namespace Kvn.Domain;

/// The two ways to write one server in an Xray outbound: nested (`vnext` / `servers`, one entry with one user) and flat (address, port and the credential right in `settings`).
/// The app keeps every server in the NESTED form: masking, validation, reports and the sing-box translation read it. Xray 26.12.22 removed the nested form, 26.11.9 reads both,
/// so the change of form lives at the two borders only: `ToStored` when a JSON server is imported, `ToFlat` right before the core gets it. Stored servers are never rewritten.
public static class XraySettings
{
    static readonly string[] Endpoint = { "address", "port" };
    static string Protocol(JsonObject outbound) => (outbound["protocol"]?.ToString() ?? "").Trim().ToLowerInvariant();
    /// The list that holds the server, and whether the credential sits in its `users`; null for a protocol that never had a nested form.
    static (string List, bool Users)? Shape(string protocol) => protocol switch
    {
        "vless" or "vmess" => ("vnext", true),
        "trojan" or "shadowsocks" => ("servers", false),
        "socks" or "http" => ("servers", true),
        _ => null,
    };
    static JsonObject? Only(JsonNode? list) => list is JsonArray { Count: 1 } a ? a[0] as JsonObject : null;

    /// The names Xray gave some fields later, and the ones the app reads (Xray still takes both). A server written with the new ones was refused («для REALITY обязателен publicKey») or shown as plain TCP.
    static readonly (string? Section, string New, string Old)[] Renamed = { (null, "method", "network"), (null, "rawSettings", "tcpSettings"), (null, "splithttpSettings", "xhttpSettings"), ("realitySettings", "password", "publicKey") };

    /// In place: an outbound of a subscription in the form and with the names the app keeps.
    public static JsonObject ToStored(JsonObject outbound)
    {
        if (outbound["protocol"] is null) return outbound;
        if (outbound["streamSettings"] is JsonObject stream)
            foreach (var (section, name, old) in Renamed)
                if ((section is null ? stream : stream[section] as JsonObject) is { } at && at[name] is not null) { at.Remove(old); Move(at, at, name, old); }   // with both present Xray takes the new one
        return ToNested(outbound);
    }

    /// In place. An outbound that is already nested, has no address, or is of another protocol is left as it is.
    public static JsonObject ToNested(JsonObject outbound)
    {
        if (Shape(Protocol(outbound)) is not { } shape || outbound["settings"] is not JsonObject settings || settings["address"] is null) return outbound;
        settings.Remove(shape.List);   // Xray itself takes the flat address first and forgets the list
        var entry = new JsonObject(); foreach (var key in Endpoint) Move(settings, entry, key);
        var rest = settings.Select(kv => kv.Key).Where(k => k != "headers").ToList();   // `headers` of an HTTP proxy belong to the outbound in both forms
        if (shape.Users) { var user = new JsonObject(); foreach (var key in rest) Move(settings, user, key); if (user.Count > 0) entry["users"] = new JsonArray(user); }   // an open proxy has no user in either form
        else foreach (var key in rest) Move(settings, entry, key);
        settings[shape.List] = new JsonArray(entry);
        return outbound;
    }

    /// In place. Several servers or several users in one outbound have no flat form: they are left for the core, which refuses them with its own words.
    public static JsonObject ToFlat(JsonObject outbound)
    {
        if (Shape(Protocol(outbound)) is not { } shape || outbound["settings"] is not JsonObject settings) return outbound;
        if (settings["address"] is not null) { settings.Remove(shape.List); return outbound; }
        if (Only(settings[shape.List]) is not { } entry || entry["address"] is null) return outbound;
        JsonObject? user = null;
        if (shape.Users && entry["users"] is JsonArray { Count: > 0 } users) { user = Only(users); if (user is null) return outbound; }
        settings.Remove(shape.List);
        foreach (var key in entry.Select(kv => kv.Key).Where(k => k != "users").ToList()) Move(entry, settings, key);
        if (user is not null) foreach (var key in user.Select(kv => kv.Key).Where(k => !Endpoint.Contains(k)).ToList()) Move(user, settings, key);
        return outbound;
    }

    static void Move(JsonObject from, JsonObject to, string key, string? name = null) { if (!from.TryGetPropertyValue(key, out var value)) return; from.Remove(key); to[name ?? key] = value; }
}
