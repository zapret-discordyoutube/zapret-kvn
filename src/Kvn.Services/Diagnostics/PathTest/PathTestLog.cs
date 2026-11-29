using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Diagnostics.PathTest;

/// ONE full log that the owner hands over whole: text for people and AI helpers, and JSONL with the same facts. No credentials, keys, subscription links or addresses: hosts appear as a stable mask,
/// real names only when the owner ticked it for this run. The line format equals the Android and Python ones: one reader for every app.
public static class PathTestLog
{
    static string Label(PathTarget t, bool names) => names ? $"{t.Ref} {t.Host}:{t.Port}" : t.Ref;
    static string Ratio(int answered, int total) => answered < 0 || total == 0 ? "n/a" : $"{answered}/{total}";
    static string Iso(double epoch) => DateTimeOffset.FromUnixTimeMilliseconds((long)(epoch * 1000)).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static string RenderText(PathEnvironment env, IReadOnlyList<PathTargetResult> results, IReadOnlyList<PathHostVerdict> verdicts, bool includeNames, bool cancelled = false)
    {
        var lines = new List<string>
        {
            "# Path test (Check connection)",
            $"app={env.AppName} {env.AppVersion} started={Iso(env.StartedAt)} tz={env.TimeZone} network={env.NetworkType} vpn={(env.VpnActive ? "on" : "off")} client={env.ClientBinary}",
            "rule: the real_client step runs the stock naive client (Chromium network stack) with the real config builder and DUMMY credentials; this test builds no hello of its own. platform_tls is only a control (a different real stack).",
        };
        lines.AddRange(env.Notes.Select(n => "note: " + n));
        if (cancelled) lines.Add("note: the pass was CANCELLED by the owner: the hosts below are the ones measured before that, the rest were not run.");
        lines.Add("");
        foreach (var result in results)
        {
            lines.Add($"== {Label(result.Target, includeNames)}{(result.Target.Control ? " (control)" : "")}");
            foreach (var a in result.Attempts)
                lines.Add($"t=+{Math.Max(0.0, a.At - env.StartedAt).ToString("0.00", CultureInfo.InvariantCulture)}s step={a.Step.Ident()} result={a.Outcome.Ident()} ms={a.Millis}" + (a.Detail.Length > 0 ? " detail=" + a.Detail : ""));
            lines.Add("");
        }
        lines.Add("-- summary");
        foreach (var v in verdicts)
        {
            lines.Add($"{Label(v.Target, includeNames)} real_client={Ratio(v.RealAnswered, v.RealTotal)} platform_tls={Ratio(v.PlatformAnswered, v.PlatformTotal)} verdict={v.Verdict.Ident()}");
            lines.Add("  " + v.Verdict.Plain());
        }
        return string.Join("\n", lines) + "\n";
    }

    static readonly JsonSerializerOptions Compact = new() { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static IReadOnlyList<string> RenderJsonLines(PathEnvironment env, IReadOnlyList<PathTargetResult> results, IReadOnlyList<PathHostVerdict> verdicts, bool includeNames)
    {
        var rows = new List<JsonObject>
        {
            new() { ["type"] = "environment", ["app"] = env.AppName, ["version"] = env.AppVersion, ["started"] = Iso(env.StartedAt), ["tz"] = env.TimeZone, ["network"] = env.NetworkType, ["vpn"] = env.VpnActive, ["client"] = env.ClientBinary },
        };
        foreach (var result in results)
        {
            var label = Label(result.Target, includeNames);
            foreach (var a in result.Attempts)
            {
                var row = new JsonObject { ["type"] = "attempt", ["host"] = label, ["control"] = result.Target.Control, ["step"] = a.Step.Ident(), ["result"] = a.Outcome.Ident(), ["ms"] = a.Millis, ["at_ms"] = (long)(Math.Max(0.0, a.At - env.StartedAt) * 1000) };
                if (a.Detail.Length > 0) row["detail"] = a.Detail;
                rows.Add(row);
            }
        }
        foreach (var v in verdicts)
            rows.Add(new JsonObject { ["type"] = "verdict", ["host"] = Label(v.Target, includeNames), ["verdict"] = v.Verdict.Ident(), ["real_answered"] = v.RealAnswered, ["real_total"] = v.RealTotal, ["platform_answered"] = v.PlatformAnswered, ["platform_total"] = v.PlatformTotal });
        return rows.Select(r => r.ToJsonString(Compact)).ToList();
    }
}
