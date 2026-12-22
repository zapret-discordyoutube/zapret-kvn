using System.Text.RegularExpressions;
namespace Kvn.Domain;

/// A config that asks sing-box for a module the shipped core is built without (2026-12-22, a smaller package: `UNUSED_BUILD_TAGS` in tools/cores/scripts/build_singbox_front.py). The app itself never writes such a config, a person can: the core
/// then says «initialize endpoint[0]: Tailscale is not included in this build, rebuild with -tags with_tailscale» and ends. This says it in words the person can act on.
public static partial class MissingCoreModule
{
    [GeneratedRegex(@"(?:initialize (?<place>[\w /]+\[\d+\]): )?(?<module>[A-Za-z][\w/ ]*?) is not included in this build")] private static partial Regex Line();

    /// The explanation, when one of the core's lines names a missing module.
    public static string? Detect(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var m = Line().Match(line ?? ""); if (!m.Success) continue;
            var place = m.Groups["place"].Value; var where = place.Length > 0 ? $" ({place})" : "";
            return m.Groups["module"].Value.StartsWith("naive", StringComparison.OrdinalIgnoreCase)
                ? $"В sing-box из этой программы нет встроенного Naive{where}: серверы Naive работают через отдельное ядро. Уберите этот сервер из конфигурации и добавьте его ссылкой на странице «Серверы»."
                : $"В sing-box из этой программы нет модуля {m.Groups["module"].Value}{where}. Уберите его из конфигурации.";
        }
        return null;
    }
}
