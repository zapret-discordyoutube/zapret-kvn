using System.Text.Json.Nodes;
namespace Kvn.Services.Reports;

/// What stood around an attempt (client-reports schema 7, live at the intake since 2026-12-30 01:19 MSK): who began it, how long the line was given, and when its server took a stream and gave the first data (the two helper cores that say it). Every key is optional; an unknown key or word refuses the
/// whole batch. Same as Android `AttemptBlock` (the age of the network, the screen and the line of the tunnel probes are Android only so far).
public sealed record AttemptBlock(string Trigger = "", long? LimitMs = null, long? EntryAnswerMs = null, long? FirstDataMs = null)
{
    /// How far the first connection to the entry came (`ReportChecks.EntryStepsLive`).
    public EntrySteps Steps { get; init; } = EntrySteps.None;
    public const string User = "user", Switch = "switch", Restart = "restart", Fallback = "fallback", Failover = "failover", Session = "session";
    static readonly HashSet<string> Triggers = new() { User, Switch, Restart, Fallback, Failover, Session };
    public static readonly AttemptBlock Empty = new();
    public bool IsEmpty => Trigger.Length == 0 && LimitMs is null && EntryAnswerMs is null && FirstDataMs is null && Steps.IsEmpty;
    public bool IsValid => (Trigger.Length == 0 || Triggers.Contains(Trigger)) && new[] { LimitMs, EntryAnswerMs, FirstDataMs }.All(ms => ms is null or (>= 0 and <= ReportContract.MaxElapsedMs)) && (Steps.IsEmpty || ReportChecks.EntryStepsLive && Steps.IsValid);
    public JsonObject Json() { var o = new JsonObject(); if (Trigger.Length > 0) o["trigger"] = Trigger; foreach (var (name, value) in new[] { ("limit_ms", LimitMs), ("entry_answer_ms", EntryAnswerMs), ("first_data_ms", FirstDataMs) }) if (value is { } ms) o[name] = ms; Steps.PutInto(o); return o; }
    public static AttemptBlock Parse(JsonNode? node) => node is JsonObject o ? new(o["trigger"]?.ToString() ?? "", Number(o["limit_ms"]), Number(o["entry_answer_ms"]), Number(o["first_data_ms"])) { Steps = ReportChecks.EntryStepsLive ? EntrySteps.Parse(o) : EntrySteps.None } : Empty;
    static long? Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<long>(out var ms) ? ms : null;
}
