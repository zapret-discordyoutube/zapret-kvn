using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Cores;

/// The control plane of a running Xray pool (port of `engines/xray/balancer_api.py`, the pruning of `engines/xray/manager.py` and `single_node_xray_config`).
/// `xray api bo` pins the balancer to one outbound: the core is not restarted, no file is rewritten, established connections stay; new ones go through the chosen server at once.
public static partial class XrayControl
{
    public const string OutboundPrefix = "__app_proxy_", BalancerTag = "__app_proxy_selector";
    /// The pause inside the call itself (the core's own default is 3 s: on a loaded PC the gRPC handshake with the local API did not fit and the start failed with "failed to dial").
    public const int ApiCallTimeoutSeconds = 8, DialAttempts = 3, MaxPoolPruneRetries = 3;
    static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(ApiCallTimeoutSeconds + 6), DialRetryPause = TimeSpan.FromMilliseconds(500);

    [GeneratedRegex(@"failed to build outbound config with tag\s+(?<tag>\S+)", RegexOptions.IgnoreCase)] private static partial Regex FailedOutbound();

    /// argv of `xray api bo`: the balancer is pinned to `outboundTag`, or released with `remove`.
    public static string[] OverrideArguments(int apiPort, string balancerTag, string outboundTag = "", bool remove = false)
    {
        if (apiPort <= 0) throw new ArgumentException("Порт API xray не задан");
        if (string.IsNullOrWhiteSpace(balancerTag)) throw new ArgumentException("Тег балансировщика не задан");
        var args = new List<string> { "api", "bo", $"--server=127.0.0.1:{apiPort}", $"--timeout={ApiCallTimeoutSeconds}", "-b", balancerTag };
        if (remove) { args.Add("-r"); return args.ToArray(); }
        if (string.IsNullOrWhiteSpace(outboundTag)) throw new ArgumentException("Тег outbound не задан");
        args.Add(outboundTag); return args.ToArray();
    }

    /// Pins the balancer. Right after a start the core may not take gRPC yet: "failed to dial" is retried, anything else is the answer.
    public static async Task<(bool Ok, string Output)> OverrideAsync(string xrayExe, int apiPort, string balancerTag, string outboundTag, CancellationToken ct = default, bool remove = false)
    {
        string[] args; try { args = OverrideArguments(apiPort, balancerTag, outboundTag, remove); } catch (ArgumentException e) { return (false, e.Message); }
        string output = "";
        for (int attempt = 0; attempt < DialAttempts; attempt++)
        {
            var psi = new ProcessStartInfo(xrayExe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            foreach (var a in args) psi.ArgumentList.Add(a);
            try
            {
                using var process = Process.Start(psi) ?? throw new InvalidOperationException("xray не запустился");
                var stdout = process.StandardOutput.ReadToEndAsync(ct); var stderr = process.StandardError.ReadToEndAsync(ct);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(CommandTimeout);
                try { await process.WaitForExitAsync(limit.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { try { process.Kill(true); } catch (InvalidOperationException) { } return (false, "xray api не ответил вовремя"); }
                output = (await stdout + await stderr).Trim();
                if (process.ExitCode == 0) return (true, output);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { return (false, $"{e.GetType().Name}: {e.Message}"); }
            if (!output.Contains("failed to dial", StringComparison.Ordinal) || attempt + 1 >= DialAttempts) break;
            await Task.Delay(DialRetryPause, ct);
        }
        return (false, output);
    }

    /// The tag of the outbound the core stopped parsing the config at, from its output; the LAST match wins (warnings come before the error itself).
    public static string FailedOutboundTag(IEnumerable<string> lines, string prefix = OutboundPrefix)
    {
        string found = "";
        foreach (var line in lines) { var m = FailedOutbound().Match(line ?? ""); if (m.Success && m.Groups["tag"].Value.StartsWith(prefix, StringComparison.Ordinal)) found = m.Groups["tag"].Value; }
        return found;
    }

    /// The core's own words for the refused outbound: the last part of its «failed to load config» chain (for example «unknown config id: gecko»).
    public static string RefusalReason(IEnumerable<string> lines)
    {
        var line = lines.LastOrDefault(l => FailedOutbound().IsMatch(l ?? "")) ?? ""; var cut = line.LastIndexOf(" > ", StringComparison.Ordinal);
        return (cut >= 0 ? line[(cut + 3)..] : line).Trim() is { Length: > 0 } r ? r : "ядро не смогло собрать его настройки";
    }

    /// Removes the outbound the core refused; false when the config has no such outbound.
    public static bool Prune(JsonObject config, string tag)
    {
        if (config["outbounds"] is not JsonArray outbounds) return false;
        var kept = outbounds.Where(o => !(o is JsonObject jo && jo["tag"]?.ToString() == tag)).Select(o => o?.DeepClone()).ToList();
        if (kept.Count == outbounds.Count) return false;
        config["outbounds"] = new JsonArray(kept.ToArray()); return true;
    }

    /// A copy of the config whose pool holds only the selected server. The emergency mode for when the control port does not answer: the selection cannot be pinned, and a random one of a hundred servers is not acceptable.
    /// Null when the config has no outbound with that tag.
    public static JsonObject? SingleNodeConfig(JsonObject config, string selectedTag)
    {
        if (config["outbounds"] is not JsonArray outbounds || !outbounds.Any(o => o is JsonObject jo && jo["tag"]?.ToString() == selectedTag)) return null;
        var reduced = (JsonObject)config.DeepClone();
        reduced["outbounds"] = new JsonArray(((JsonArray)reduced["outbounds"]!).Where(o => !(o is JsonObject jo && (jo["tag"]?.ToString() ?? "").StartsWith(OutboundPrefix, StringComparison.Ordinal) && jo["tag"]?.ToString() != selectedTag)).Select(o => o?.DeepClone()).ToArray());
        return reduced;
    }

    /// What to start after the core refused the config: without the server it named, or, when it named none or too many were refused already, with the selected server alone. The other servers of a list must never keep the
    /// selected one from connecting: a list with seven rows the core cannot build ended every start (intake 2026-12-25, 51 failed starts of one person). Null: nothing is left to try.
    public static (JsonObject Config, bool Alone)? AfterRefusal(JsonObject config, string tag, string selected, int attempt)
    {
        if (tag.Length > 0 && tag == selected) return null;
        if (tag.Length > 0 && attempt < MaxPoolPruneRetries) { var pruned = (JsonObject)config.DeepClone(); if (Prune(pruned, tag)) return (pruned, false); }
        return PoolSize(config) >= 2 && SingleNodeConfig(config, selected) is { } alone ? (alone, true) : null;
    }

    /// How many pool servers the config still holds.
    public static int PoolSize(JsonObject config) => (config["outbounds"] as JsonArray)?.Count(o => o is JsonObject jo && (jo["tag"]?.ToString() ?? "").StartsWith(OutboundPrefix, StringComparison.Ordinal) && jo["tag"]?.ToString() != BalancerTag) ?? 0;
}
