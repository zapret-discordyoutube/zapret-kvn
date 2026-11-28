using System.Text.Json.Nodes;
namespace Kvn.Masking;

/// sing-box's own TLS fragmentation for the TLS protocols sing-box owns (client side, REALITY ignores it). Port of `masking/singbox.py`.
public static class SingboxRules
{
    public static readonly HashSet<string> Protocols = new() { "anytls", "http", "shadowtls" };
    public const int MaxFallbackDelayMs = 10_000;

    public static List<Problem> Validate(SingboxFragment f)
    {
        var problems = new List<Problem>();
        if (f.FallbackDelayMs is { } d && (d < 1 || d > MaxFallbackDelayMs)) problems.Add(new("singbox.fallbackDelayMs", $"Задержка: от 1 до {MaxFallbackDelayMs} мс."));
        if (f.Enabled && !f.Fragment && !f.RecordFragment) problems.Add(new("singbox.fragment", "Не выбран ни один способ фрагментации: ничего не изменится.", false));
        return problems;
    }

    public static bool Applies(ServerShape s) => s.Core == MaskCore.Singbox && Protocols.Contains(s.Protocol) && s.Security == "tls";

    public static (JsonObject Outbound, List<string> Notes) Emit(JsonObject outbound, SingboxFragment f, ServerShape s)
    {
        if (!f.Enabled || s.Core != MaskCore.Singbox || !Protocols.Contains(s.Protocol)) return (outbound, new());
        if (outbound["tls"] is not JsonObject tls || !J.IsTrue(tls["enabled"])) return (outbound, new() { "Фрагментация TLS не применена: у сервера нет TLS." });
        if (tls["reality"] is JsonObject reality && J.IsTrue(reality["enabled"])) return (outbound, new() { "Фрагментация TLS не применена: REALITY её обходит." });
        var updated = new JsonObject(); foreach (var (k, v) in tls) if (k is not ("fragment" or "record_fragment" or "fragment_fallback_delay")) updated[k] = v?.DeepClone();
        if (f.Fragment) updated["fragment"] = true;
        if (f.RecordFragment) updated["record_fragment"] = true;
        if (f.FallbackDelayMs is { } d) updated["fragment_fallback_delay"] = $"{d}ms";
        var copy = new JsonObject(); foreach (var (k, v) in outbound) copy[k] = k == "tls" ? updated : v?.DeepClone();
        return (copy, new());
    }
}
