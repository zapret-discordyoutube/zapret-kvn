using System.Text.RegularExpressions;
namespace Kvn.Services;

/// One line of core output as the journal shows it: the level is what the core itself says (never a guess from words inside the message, which once turned
/// Xray's "common/errors" warnings into errors), colour codes and the core's own timestamp are removed (the journal adds its own).
public static partial class CoreLogLine
{
    [GeneratedRegex(@"\x1B\[[0-9;]*m")] private static partial Regex Ansi();
    // Xray: "2026/11/27 19:32:46.850825 [Warning] core: ..."; sing-box: "-0400 2026-11-27 19:32:47 ERROR inbound/http[http-in]: ..."
    [GeneratedRegex(@"^(?:[+-]\d{4} )?\d{4}[-/]\d{2}[-/]\d{2} \d{2}:\d{2}:\d{2}(?:\.\d+)? ")] private static partial Regex Stamp();
    [GeneratedRegex(@"^\[(Debug|Info|Warning|Error)\] ")] private static partial Regex Xray();
    [GeneratedRegex(@"^(FATAL|PANIC|ERROR|WARN|INFO|DEBUG|TRACE)\b ?")] private static partial Regex Sing();

    public static (string Level, string Text) Parse(string line)
    {
        var t = Stamp().Replace(Ansi().Replace(line, "").Trim(), ""); var level = "INFO";
        var x = Xray().Match(t);
        if (x.Success) { level = x.Groups[1].Value switch { "Error" => "ERROR", "Warning" => "WARN", _ => "INFO" }; t = t[x.Length..]; }
        else { var g = Sing().Match(t); if (g.Success) { level = g.Groups[1].Value switch { "FATAL" or "PANIC" or "ERROR" => "ERROR", "WARN" => "WARN", _ => "INFO" }; t = t[g.Length..]; } }
        // a failure the shared catalog calls record_only is not an error of the app: the program on this PC closed its own connection to the local proxy, a stream was cancelled (owner 2026-11-30: «fixing the error» on those red rows)
        if (level == "ERROR" && Kvn.Cores.RuntimeErrors.Classify(t) is (var code, "record_only")) level = code == Kvn.Cores.RuntimeErrors.DestinationUnreachableCode ? "WARN" : "INFO";
        return (level, t);
    }
}
