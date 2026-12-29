using System.Text.Json.Nodes;
namespace Kvn.Services.Reports;

/// What stood around an attempt (client-reports schema 7, live at the intake since 2026-12-30 01:19 MSK): who began it and how long the line was given. Every key is optional; an unknown key or word refuses the
/// whole batch. Same as Android `AttemptBlock` (the age of the network, the screen and the line of the tunnel probes are Android only so far).
public sealed record AttemptBlock(string Trigger = "", long? LimitMs = null)
{
    public const string User = "user", Switch = "switch", Restart = "restart", Fallback = "fallback", Failover = "failover", Session = "session";
    static readonly HashSet<string> Triggers = new() { User, Switch, Restart, Fallback, Failover, Session };
    public static readonly AttemptBlock Empty = new();
    public bool IsEmpty => Trigger.Length == 0 && LimitMs is null;
    public bool IsValid => (Trigger.Length == 0 || Triggers.Contains(Trigger)) && (LimitMs is null or (>= 0 and <= ReportContract.MaxElapsedMs));
    public JsonObject Json() { var o = new JsonObject(); if (Trigger.Length > 0) o["trigger"] = Trigger; if (LimitMs is { } ms) o["limit_ms"] = ms; return o; }
    public static AttemptBlock Parse(JsonNode? node) => node is JsonObject o ? new(o["trigger"]?.ToString() ?? "", o["limit_ms"] is JsonValue v && v.TryGetValue<long>(out var ms) ? ms : null) : Empty;
}
