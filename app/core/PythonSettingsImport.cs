using System.Text.Json.Nodes;
namespace Kvn.Core;

/// Carries the settings of the old (Python) app over to the new app's `Settings` (owner's plan of the move: the new app offers to import servers, subscriptions, favourites and the main settings on its first start).
/// Only what exists in both apps is taken, each value only when the old file really holds it; what the new app does not have is listed by `Kvn.Services.Migration.PythonSettings.NotCarried`, with the reason.
public static class PythonSettingsImport
{
    /// Returns how many settings were taken.
    public static int Apply(JsonObject state, Settings cfg)
    {
        if (state["settings"] is not JsonObject s) return 0; int n = 0;
        bool Has(string key) => s.ContainsKey(key) && s[key] is not null;
        void Bool(string key, Action<bool> set) { if (Has(key) && s[key] is JsonValue v && v.TryGetValue<bool>(out var b)) { set(b); n++; } }
        void Int(string key, Action<int> set) { if (Has(key) && s[key] is JsonValue v && v.TryGetValue<int>(out var i)) { set(i); n++; } }
        void Text(string key, Action<string> set) { if (Has(key) && s[key] is JsonValue v && v.TryGetValue<string>(out var t)) { set(t); n++; } }

        Text("theme", t => cfg.ThemeIndex = t switch { "light" => 1, "dark" => 2, _ => 0 });
        Text("accent_color", c => { if (c.Length == 7 && c[0] == '#') { cfg.AccentHex = c; cfg.AccentFollowsSystem = false; } });
        Bool("auto_connect_last", b => cfg.AutoConnect = b); Bool("start_minimized", b => cfg.StartMinimized = b); Bool("enable_system_proxy", b => cfg.SystemProxy = b); Bool("lan_proxy_enabled", b => cfg.LanProxy = b);
        Bool("launch_on_startup", b => cfg.LaunchOnStartup = b); Bool("auto_reconnect_enabled", b => cfg.AutoReconnect = b); Bool("reconnect_on_network_change", b => cfg.ReconnectOnNetworkChange = b);
        Bool("server_ipv6_first", b => cfg.ServerIpv6First = b); Bool("warp_entry_hop", b => cfg.WarpEntry = b); Bool("tun_mode", b => cfg.Tun = b); Bool("nav_expanded", b => cfg.NavPaneOpen = b); Bool("tour_done", b => cfg.TourDone = b);
        Int("window_width", w => { if (w >= 600) cfg.WinW = w; }); Int("window_height", h => { if (h >= 400) cfg.WinH = h; });
        if (Has("window_x") && Has("window_y") && s["window_x"] is JsonValue wx && wx.TryGetValue<int>(out var x) && s["window_y"] is JsonValue wy && wy.TryGetValue<int>(out var y) && x >= 0 && y >= 0) { cfg.WinX = x; cfg.WinY = y; n++; }
        Text("zapret_preset", t => cfg.ZapretPreset = t); Bool("zapret_autostart", b => cfg.ZapretAutostart = b);
        if (s["zapret_target"] is JsonObject z)
        {
            string ZText(string key) => z[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t ?? "" : ""; bool ZBool(string key, bool d) => z[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : d;
            var legacyId = ZText("udp_strategy_id"); var legacyCustom = ZText("udp_custom_args");   // a state older than 0.8.3 had one strategy for every UDP kind
            cfg.ZapretTcpEnabled = ZBool("tcp_proxy_enabled", true); cfg.ZapretQuicEnabled = ZBool("quic_proxy_enabled", false); cfg.ZapretWireguardEnabled = ZBool("wireguard_enabled", false);
            cfg.ZapretTcpStrategy = ZText("tcp_strategy_id"); cfg.ZapretQuicStrategy = ZText("quic_strategy_id") is { Length: > 0 } q ? q : legacyId; cfg.ZapretWireguardStrategy = ZText("wireguard_strategy_id") is { Length: > 0 } w ? w : legacyId;
            cfg.ZapretTcpCustom = ZText("tcp_custom_args"); cfg.ZapretQuicCustom = ZText("quic_custom_args") is { Length: > 0 } qc ? qc : legacyCustom; cfg.ZapretWireguardCustom = ZText("wireguard_custom_args") is { Length: > 0 } wc ? wc : legacyCustom; n++;
        }
        Bool("auto_switch_enabled", b => cfg.AutoSwitch = b); Int("auto_switch_cooldown_sec", c => cfg.CooldownSeconds = c);
        Bool("share_updates_lan", b => cfg.ShareUpdatesLan = b); Bool("share_updates_internet", b => cfg.ShareUpdatesInternet = b);
        Bool("subscriptions_auto_update", b => cfg.SubscriptionsAutoUpdate = b); Bool("subscriptions_check_on_startup", b => cfg.SubscriptionsCheckOnStartup = b); Int("subscriptions_check_interval_min", m => cfg.SubscriptionsCheckMinutes = m);
        Bool("check_updates", b => cfg.AutoUpdate = b);
        if (s["masking"] is JsonObject mask && mask.Count > 0) { cfg.MaskingDocument = mask.ToJsonString(); n++; }
        if (s["service_slot_pins"] is JsonObject pins && pins.Count > 0) { var map = new Dictionary<string, string>(); foreach (var (slot, id) in pins) if (id is JsonValue v && v.TryGetValue<string>(out var sid) && sid.Length > 0) map[slot] = sid; if (map.Count > 0) { cfg.ServiceSlotPins = map; n++; } }
        return n;
    }
}
