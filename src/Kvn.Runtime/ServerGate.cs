using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// The program never floods a server (owner 2026-12-25: «исправим запрет квн чтобы он не ддосил сервера», after 1610 dials in 13 s of a PC without a network and 2019 connections of one person to one entry). The gate itself, with its numbers, is
/// `common/servergate` of the core (patch server-gate, the same code as Android 0059 and 0060); here the outbounds that reach a server over TCP are marked, in the copy the core is started with, never in the stored template or the plan.
/// Xray dials its servers through the protect inbound, so that rule gets a direct outbound of its own: the ordinary `direct` goes to sites and is not counted. Under the WARP entry the rule already names the hop, and there the server is reached through the tunnel
/// of WARP. Hysteria, TUIC and WireGuard keep one UDP session.
public static class ServerGate
{
    public const string Field = "server_gate", DirectTag = "__app_server";
    static readonly HashSet<string> TcpServers = new() { "vless", "vmess", "trojan", "shadowsocks", "socks", "http", "anytls", "shadowtls" };

    static bool IsLoopback(JsonObject o) => o["server"]?.ToString() is not { Length: > 0 } s || s == "localhost" || System.Net.IPAddress.TryParse(s.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip);

    public static JsonObject Mark(JsonObject config)
    {
        var copy = (JsonObject)config.DeepClone(); if (copy["outbounds"] is not JsonArray outbounds) return copy;
        // the relays to the native cores are loopback SOCKS outbounds: the core behind them dials the server, not they
        foreach (var o in outbounds.OfType<JsonObject>()) if (o["type"]?.ToString() is { } type && TcpServers.Contains(type) && !IsLoopback(o)) o[Field] = true;
        var protect = (copy["route"]?["rules"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(r => r["outbound"]?.ToString() == "direct" && r["inbound"] is JsonArray { Count: 1 } ib && ib[0]?.ToString() == RuntimePlanner.ProtectInboundTag);
        if (protect is null || outbounds.OfType<JsonObject>().FirstOrDefault(o => o["tag"]?.ToString() == "direct" && o["type"]?.ToString() == "direct") is not { } direct) return copy;
        var server = (JsonObject)direct.DeepClone(); server["tag"] = DirectTag; server[Field] = true; if (WsEarlyData.Enabled) server["connect_timeout"] ??= WsEarlyData.ConnectTimeout; outbounds.Add(server); protect["outbound"] = DirectTag; return copy;
    }
}
