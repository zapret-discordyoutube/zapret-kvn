namespace Kvn.Masking;

public sealed record Effective(MaskSet Masking, IReadOnlyList<string> Notes) { public bool IsEmpty => Masking.IsEmpty; }

/// The one decision "which masking does this server get" (port of `masking/merge.py`). Master switch off or override OFF: nothing. CUSTOM: each section present replaces the global one (even disabled),
/// absent sections fall back to global. A section that does not fit the server's native core, or has a validation error, is dropped with a note.
public static class Merge
{
    public static Effective Of(MaskingSettings settings, string? serverKey, ServerShape shape)
    {
        if (!settings.Enabled) return new(MaskSet.None, Array.Empty<string>());
        var over = settings.OverrideFor(serverKey);
        if (over.Kind == OverrideKind.Off) return new(MaskSet.None, new[] { "Маскировка выключена для этого сервера." });
        var chosen = settings.Global;
        if (over.Kind == OverrideKind.Custom) { var c = over.Content; chosen = new MaskSet { WireGuard = c.WireGuard ?? chosen.WireGuard, Xray = c.Xray ?? chosen.Xray, Singbox = c.Singbox ?? chosen.Singbox }; }
        var notes = new List<string>();
        var wireguard = chosen.WireGuard is { Enabled: true } w ? w : null;
        if (wireguard is not null)
        {
            if (shape.Core != MaskCore.Amnezia) wireguard = null;
            else if (Problem.Errors(WireGuardRules.Validate(wireguard)).Count > 0) { notes.Add("WireGuard-маскировка пропущена: в ней ошибка."); wireguard = null; }
        }
        var xray = chosen.Xray is { Enabled: true } x ? x : null;
        if (xray is not null)
        {
            if (shape.Core != MaskCore.Xray) xray = null;
            else if (Problem.Errors(XrayRules.Validate(xray)).Count > 0) { notes.Add("Настройки Xray пропущены: в них ошибка."); xray = null; }
        }
        var singbox = chosen.Singbox is { Enabled: true } s ? s : null;
        if (singbox is not null)
        {
            if (!SingboxRules.Applies(shape)) singbox = null;
            else if (Problem.Errors(SingboxRules.Validate(singbox)).Count > 0) { notes.Add("Фрагментация TLS пропущена: в ней ошибка."); singbox = null; }
        }
        if (shape.Core == MaskCore.Hysteria && !chosen.IsEmpty) notes.Add("Для Hysteria2 маскировка задаётся в самой ссылке (obfs salamander).");
        return new(new MaskSet { WireGuard = wireguard, Xray = xray, Singbox = singbox }, notes);
    }
}
