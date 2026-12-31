using System.Text.Json.Nodes;
namespace Kvn.Runtime;

/// How long a connection inside Xray may be silent (owner 2026-12-31: a live connection is never cut by us). Without a policy Xray closes every connection where nothing went either way for 300 s: a messenger that asks its server once in ten minutes, a remote console, a paused
/// call lost their connection although both sides were alive. A dead side is found by TCP itself (keep-alive) and by the program that owns the connection, so the limit here is a day. What the person wrote in an own policy stays. A setting, no core patch; Android has the same day
/// in the core (`protocol/xraycore/config.go`). The server has a limit of its own.
public static class XrayPatience
{
    public const int Seconds = 86400;
    public static JsonObject Apply(JsonObject config)
    {
        if (config["policy"] is not JsonObject policy) { if (config["policy"] is not null) return config; policy = new JsonObject(); config["policy"] = policy; }
        if (policy["levels"] is not JsonObject levels) { if (policy["levels"] is not null) return config; levels = new JsonObject(); policy["levels"] = levels; }
        if (levels["0"] is not JsonObject level) { if (levels["0"] is not null) return config; level = new JsonObject(); levels["0"] = level; }
        if (level["connIdle"] is null) level["connIdle"] = Seconds;
        return config;
    }
}
