using System.Text;
using System.Text.Json.Nodes;
using Kvn.Services.Reports;
namespace Kvn.Services.Problems;

/// One problem of the person's program: the same error is one entry with a counter (the signature of `ErrorSignatures`), whatever changed in its numbers and names.
public sealed record Problem(string Sig, string Code, string Title, ProblemSeverity Severity, string Source, string Text, int Count, DateTime First, DateTime Last, string Version);

/// Errors and warnings kept apart from the big journal (owner 2026-12-26: «храним отдельно, чтобы сразу видеть»): `logs\\problems.json` = the list the page shows, over restarts, at most `MaxKept` for `MaxAge`;
/// `logs\\errors.log` = every such line with its type and severity, for support. The texts come here already redacted. Any thread; the disk is touched only by `Save`, which the caller runs off the window thread.
public sealed class ProblemJournal(string? directory, Func<DateTime>? now = null)
{
    public const int MaxKept = 200, UrgentPerHour = 20; public static readonly TimeSpan MaxAge = TimeSpan.FromDays(14), UrgentAgain = ErrorSignatures.Window; const long MaxLog = 1024 * 1024; const int MaxText = 1500;
    readonly Func<DateTime> _now = now ?? (() => DateTime.Now); readonly object _gate = new(), _disk = new(); readonly Dictionary<string, Problem> _all = new(); readonly StringBuilder _lines = new(); readonly Dictionary<string, DateTime> _urgent = new(); readonly Queue<DateTime> _sent = new(); bool _dirty;

    /// Notes one line. True = it should go to the service at once: an error of this kind has not been sent for a window, and the hour's budget is not spent (a program that fails in a loop must not flood its own connection).
    public bool Note(DateTime at, ProblemKind kind, string errorKind, string source, string signed, string text, string version)
    {
        var sig = ErrorSignatures.Sig(errorKind, source, "", ErrorSignatures.Normalize(signed), null); if (text.Length > MaxText) text = text[..MaxText] + "…";
        lock (_gate)
        {
            _all[sig] = _all.TryGetValue(sig, out var p) ? p with { Count = p.Count + 1, Last = at, Text = text, Severity = (ProblemSeverity)Math.Max((int)p.Severity, (int)kind.Severity), Version = version } : new Problem(sig, kind.Code, kind.Title, kind.Severity, source, text, 1, at, at, version);
            if (_all.Count > MaxKept) _all.Remove(_all.Values.OrderBy(x => x.Severity).ThenBy(x => x.Last).First().Sig);   // the mildest and oldest goes first
            _lines.Append($"{at:yyyy-MM-dd HH:mm:ss.fff} {ProblemCatalog.SeverityCode(kind.Severity),-8} {kind.Code,-14} {source,-8} {text}{Environment.NewLine}"); _dirty = true;
            var t = _now(); if (_urgent.TryGetValue(sig, out var was) && t - was < UrgentAgain) return false; while (_sent.Count > 0 && t - _sent.Peek() > TimeSpan.FromHours(1)) _sent.Dequeue(); if (_sent.Count >= UrgentPerHour) return false;
            _urgent[sig] = t; _sent.Enqueue(t); if (_urgent.Count > 500) foreach (var old in _urgent.Where(x => t - x.Value >= UrgentAgain).Select(x => x.Key).ToList()) _urgent.Remove(old); return true;
        }
    }

    /// The worst first, then the newest.
    public IReadOnlyList<Problem> Snapshot() { lock (_gate) return _all.Values.OrderByDescending(p => p.Severity).ThenByDescending(p => p.Last).ToList(); }
    public bool Pending { get { lock (_gate) return _dirty; } }
    public void Clear() { lock (_gate) { _all.Clear(); _dirty = true; } }

    string ListFile => Path.Combine(directory!, "problems.json"); string LogFile => Path.Combine(directory!, "errors.log");
    public void Load()
    {
        if (directory is null) return;
        try
        {
            if (!File.Exists(ListFile) || JsonNode.Parse(File.ReadAllText(ListFile))?["problems"] is not JsonArray a) return; var oldest = _now() - MaxAge;
            lock (_gate) foreach (var o in a.OfType<JsonObject>())
            {
                string S(string k) => o[k]?.GetValue<string>() ?? ""; var last = DateTime.Parse(S("last"), System.Globalization.CultureInfo.InvariantCulture); if (last < oldest || S("sig").Length == 0) continue;
                _all.TryAdd(S("sig"), new Problem(S("sig"), S("type"), ProblemCatalog.Titles.GetValueOrDefault(S("type"), "Прочее"), ProblemCatalog.ParseSeverity(S("severity")), S("source"), S("text"), o["count"]?.GetValue<int>() ?? 1, DateTime.Parse(S("first"), System.Globalization.CultureInfo.InvariantCulture), last, S("version")));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException or InvalidOperationException) { }   // a broken list is an empty one: it is rebuilt from the next lines
    }

    public JsonObject Document() => new() { ["schema"] = 1, ["problems"] = new JsonArray(Snapshot().Select(p => (JsonNode)new JsonObject { ["sig"] = p.Sig, ["severity"] = ProblemCatalog.SeverityCode(p.Severity), ["type"] = p.Code, ["title"] = p.Title, ["source"] = p.Source, ["text"] = p.Text, ["count"] = p.Count, ["first"] = p.First.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), ["last"] = p.Last.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), ["version"] = p.Version }).ToArray()) };

    public void Save()
    {
        if (directory is null) return;
        lock (_disk)
        {
            string lines; lock (_gate) { if (!_dirty) return; _dirty = false; lines = _lines.ToString(); _lines.Clear(); }
            try
            {
                Directory.CreateDirectory(directory); var tmp = ListFile + ".tmp"; File.WriteAllText(tmp, Document().ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true })); File.Move(tmp, ListFile, true);
                if (lines.Length == 0) return; if (File.Exists(LogFile) && new FileInfo(LogFile).Length > MaxLog) File.Move(LogFile, Path.Combine(directory, "errors.1.log"), true); File.AppendAllText(LogFile, lines);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
