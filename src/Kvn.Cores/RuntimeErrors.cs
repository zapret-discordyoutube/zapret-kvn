using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Cores;

/// Core error evidence (port of `diagnostics/runtime_errors.py`). Classification never replaces the original message. `runtime-errors.json` is shared byte for byte with Android and Python: unknown core errors remain visible and terminal; a parser
/// must never invent a server diagnosis. One relayed connection failing because the authenticated server could not reach its destination (node network policy, a dead site) is marked `record_only` for every engine: it proves the tunnel is alive,
/// so it never starts a transport failure episode or a failover.
public sealed record RuntimeFailure(string Component, string Stage, string Message, string Code = "CORE_UNCLASSIFIED", string Action = "stop", int SessionGeneration = 0, int TargetGeneration = 0, string TargetId = "");
public sealed record RecordedRuntimeFailure(RuntimeFailure Failure, double FirstSeen, double LastSeen, int Occurrences = 1);

public static class RuntimeErrors
{
    public const string DestinationUnreachableCode = "TARGET_DESTINATION_UNREACHABLE";
    public const int MaxJournalRecords = 300;
    static readonly (string Code, string Action, Regex Pattern)[] Rules; static readonly string UnknownCode;
    static readonly Regex Volatile = new(@"\d+", RegexOptions.Compiled), CoreErrorLine = new(@"\b(?:error|fatal|panic|warn(?:ing)?|rejected)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        DeprecationNotice = new(@"\[Warning\]\s+\S+:\s+The feature\b.+\bis deprecated\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), LeadingTimestamp = new(@"^\d{4}/\d{2}/\d{2} [\d:.]+ ", RegexOptions.Compiled);

    static RuntimeErrors()
    {
        using var stream = typeof(RuntimeErrors).Assembly.GetManifestResourceStream("runtime-errors.json") ?? throw new InvalidOperationException("runtime-errors.json is not embedded"); using var reader = new StreamReader(stream);
        var catalog = JsonNode.Parse(reader.ReadToEnd())!.AsObject(); UnknownCode = catalog["unknown_code"]!.ToString();
        Rules = catalog["rules"]!.AsArray().Select(r => (r!["code"]!.ToString(), r["action"]!.ToString(), new Regex(r["pattern"]!.ToString(), RegexOptions.IgnoreCase | RegexOptions.Compiled))).ToArray();
    }

    public static (string Code, string Action) Classify(string message)
    {
        foreach (var (code, action, pattern) in Rules) if (pattern.IsMatch(message)) return (code, action);
        return (UnknownCode, "stop");
    }

    public static RuntimeFailure CoreFailure(string component, string stage, string message, int session = 0, int target = 0, string targetId = "")
    {
        var (code, action) = Classify(message); return new RuntimeFailure(component, stage, message, code, action, session, target, targetId);
    }

    public static bool IsCoreErrorLine(string message) => CoreErrorLine.IsMatch(message);

    /// Xray prints «The feature ... is deprecated» for every outbound of the pool (WebSocket, gRPC): with a hundred nodes that is hundreds of equal lines per start. It is not a failure - the core works - so these do not go into the error
    /// journal; the log keeps one line per text and a counter of repeats.
    public static bool IsDeprecationNotice(string message) => DeprecationNotice.IsMatch(message);

    public static string GroupingText(string message) => Volatile.Replace(message, "#");

    /// Lets the first appearance of a text through, only counts repeats.
    public sealed class RepeatedNoticeFilter
    {
        readonly Dictionary<(string, string), int> _counts = new(); readonly Dictionary<(string, string), string> _samples = new(); readonly object _lock = new();
        public bool FirstTime(string engine, string line)
        {
            lock (_lock) { var key = (engine, GroupingText(line)); var count = _counts.GetValueOrDefault(key) + 1; _counts[key] = count; if (count == 1) _samples[key] = line; return count == 1; }
        }
        /// The «N repeats hidden» lines of an engine; the counters are reset.
        public List<string> DrainSummary(string engine)
        {
            lock (_lock)
            {
                var lines = new List<string>();
                foreach (var key in _counts.Keys.Where(k => k.Item1 == engine).ToList())
                {
                    var hidden = _counts[key] - 1; _counts.Remove(key); var sample = _samples.GetValueOrDefault(key, ""); _samples.Remove(key);
                    if (hidden > 0) { var text = LeadingTimestamp.Replace(sample, ""); lines.Add($"[{engine}] скрыто повторов: {hidden} — {(text.Length > 160 ? text[..160] : text)}"); }
                }
                return lines;
            }
        }
    }

    /// Error evidence is independent of the bounded traffic/UI log. The records are grouped by what they say (numbers - time, id, ports - do not tell one from another; the last original text is kept) and limited to `max`: on overflow the record not
    /// seen for the longest goes. The snapshot is in the order of the first appearance. (Without the limit every log line with a new time, connection id or port became its own record and the journal grew for ever.)
    public sealed class Journal(int max = MaxJournalRecords, Func<double>? now = null)
    {
        readonly Dictionary<string, RecordedRuntimeFailure> _records = new(); readonly List<string> _order = new(); readonly object _lock = new(); readonly int _max = Math.Max(1, max); readonly Func<double> _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);

        static string Key(RuntimeFailure f) => string.Join('\u0001', f.Component, f.Stage, f.Code, f.Action, f.SessionGeneration, f.TargetGeneration, f.TargetId, GroupingText(f.Message));

        public void Record(RuntimeFailure failure)
        {
            var t = _now(); var key = Key(failure);
            lock (_lock)
            {
                var previous = _records.GetValueOrDefault(key);
                if (previous is null) _order.Add(key);
                _records[key] = new RecordedRuntimeFailure(failure, previous?.FirstSeen ?? t, t, previous is null ? 1 : previous.Occurrences + 1);
                if (_records.Count > _max) { var stale = _order.OrderBy(k => _records[k].LastSeen).First(); _records.Remove(stale); _order.Remove(stale); }   // the first of the least recently seen, like Python's `min`
            }
        }
        public int Count { get { lock (_lock) return _records.Count; } }
        public IReadOnlyList<RecordedRuntimeFailure> Snapshot() { lock (_lock) return _order.Select(k => _records[k]).ToList(); }
    }
}
