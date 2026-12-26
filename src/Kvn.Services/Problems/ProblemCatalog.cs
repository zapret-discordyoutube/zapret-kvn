using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services.Problems;

/// How bad it is for the person: Warning = the program got round it or something is slow, Error = something asked for did not work, Critical = the program or its core stopped.
public enum ProblemSeverity { Warning, Error, Critical }

/// What went wrong: `Code` goes to the intake and into the files, `Title` is what the person reads.
public sealed record ProblemKind(string Code, string Title, ProblemSeverity Severity);

/// The type and the severity of every WARN/ERROR line (owner 2026-12-26: «чтобы у каждого был тип ошибки и её критичность», the same in all our programs: «одинаково, это важно»). The types, their names and the rules are in
/// `problem-types.json`, byte for byte the same on Android; Zapret GUI uses its codes and names. The first rule that matches the source of the line and its words wins; what no rule knows is «other», never a guess.
public static class ProblemCatalog
{
    public const string Crash = "app.crash", Other = "other";
    static readonly Regex Milliseconds = new(@"(\d+) мс", RegexOptions.Compiled);
    sealed record Rule(ProblemKind Kind, bool ByLevel, Regex? Text, string[] Sources, long ErrorFromMs);
    static readonly Rule[] Rules; static readonly ProblemKind OtherKind; static readonly Dictionary<ProblemSeverity, string> SeverityNames;
    public static ProblemKind Exception { get; }
    /// An exception: critical when it ended the program, an error when it was caught and the program goes on.
    public static ProblemKind ExceptionOf(bool survived) => survived ? Exception with { Severity = ProblemSeverity.Error } : Exception;
    /// Every code with its title.
    public static IReadOnlyDictionary<string, string> Titles { get; }

    static ProblemCatalog()
    {
        using var stream = typeof(ProblemCatalog).Assembly.GetManifestResourceStream("problem-types.json") ?? throw new InvalidOperationException("problem-types.json is not embedded"); using var reader = new StreamReader(stream); var doc = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
        static ProblemKind Kind(JsonObject o) => new(o["code"]!.ToString(), o["title"]!.ToString(), ParseSeverity(o["severity"]?.ToString()));
        Rules = doc["rules"]!.AsArray().OfType<JsonObject>().Select(o => new Rule(Kind(o), o["severity"] is null, o["text"] is { } t ? new Regex(t.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled) : null, (o["sources"] as JsonArray)?.Select(s => s!.ToString()).ToArray() ?? Array.Empty<string>(), o["error_from_ms"]?.GetValue<long>() ?? 0)).ToArray();
        Exception = Kind(doc["fixed"]!["crash"]!.AsObject()); OtherKind = Kind(doc["fixed"]!["other"]!.AsObject()); SeverityNames = Enum.GetValues<ProblemSeverity>().ToDictionary(s => s, s => doc["severities"]![SeverityCode(s)]!.ToString());
        var titles = new Dictionary<string, string>(); foreach (var k in Rules.Select(r => r.Kind).Append(Exception).Append(OtherKind)) titles[k.Code] = k.Title; Titles = titles;   // of two rules with one code the later, general one names it
    }

    public static ProblemKind Classify(string level, string source, string text)
    {
        var byLevel = level == "ERROR" ? ProblemSeverity.Error : ProblemSeverity.Warning;
        foreach (var r in Rules)
        {
            if (r.Sources.Length > 0 && !r.Sources.Any(s => source.Equals(s, StringComparison.OrdinalIgnoreCase) || source.StartsWith(s + "-", StringComparison.OrdinalIgnoreCase)) || r.Text is not null && !r.Text.IsMatch(text)) continue;
            if (r.ErrorFromMs > 0 && Milliseconds.Match(text) is { Success: true } m && long.TryParse(m.Groups[1].Value, out var ms) && ms >= r.ErrorFromMs) return r.Kind with { Severity = ProblemSeverity.Error };   // five seconds of a dead window is a failure for the person
            return r.ByLevel ? r.Kind with { Severity = byLevel } : r.Kind;
        }
        return OtherKind with { Severity = byLevel };
    }

    public static string SeverityCode(ProblemSeverity s) => s switch { ProblemSeverity.Critical => "critical", ProblemSeverity.Error => "error", _ => "warning" };
    public static string SeverityTitle(ProblemSeverity s) => SeverityNames[s];
    public static ProblemSeverity ParseSeverity(string? s) => s switch { "critical" => ProblemSeverity.Critical, "error" => ProblemSeverity.Error, _ => ProblemSeverity.Warning };
}
