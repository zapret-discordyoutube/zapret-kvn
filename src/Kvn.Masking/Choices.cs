namespace Kvn.Masking;

/// What the "Маскировка" controls show and write: preset choices for the global set and for one server. Pure, so the page and the node menu stay dumb views (port of `masking/choices.py`).
/// A global section the user tuned beyond the presets reads as CUSTOM and is kept as is until the user picks another choice for that section.
public static class Choices
{
    public const string NoneId = "off", CustomId = "custom", CustomTitle = "Свои значения";
    public static readonly (string Id, string Title)[] WireGuardChoices = { (NoneId, "Выключена"), ("wg-dns", "Плановый DNS"), ("wg-more-junk", "Больше мусора"), ("wg-junk-only", "Только junk") };
    public static readonly (string Id, string Title)[] XmuxChoices = { (NoneId, "Выключено"), ("xmux-default", "Как в ядре"), ("xmux-rotate", "Частая смена"), ("xmux-few", "Мало соединений") };
    public static readonly (string Id, string Title)[] DesyncChoices = { (NoneId, "Выключены"), ("desync-fake", "Обманка"), ("desync-disorder", "Беспорядок пакетов") };

    static Preset? PresetOf(string id) => Presets.All().FirstOrDefault(p => p.Id == id);

    public static string WireGuardChoice(MaskSet m)
    {
        if (m.WireGuard is not { Enabled: true } section) return NoneId;
        foreach (var (id, _) in WireGuardChoices.Skip(1)) if (PresetOf(id) is { } p && Equals(p.Masking.WireGuard, section)) return id;
        return CustomId;
    }

    public static string XmuxChoice(MaskSet m)
    {
        var xmux = m.Xray is { Enabled: true } ? m.Xray.Xmux : null; if (xmux is null) return NoneId;
        foreach (var (id, _) in XmuxChoices.Skip(1)) if (PresetOf(id) is { } p && p.Masking.Xray is { } px && Equals(px.Xmux, xmux)) return id;
        return CustomId;
    }

    public static string DesyncChoice(MaskSet m)
    {
        var d = m.Xray is { Enabled: true } ? m.Xray.Desync : null; if (d is not { Enabled: true }) return NoneId;
        foreach (var (id, _) in DesyncChoices.Skip(1)) if (PresetOf(id) is { } p && p.Masking.Xray is { } px && Equals(px.Desync, d)) return id;
        return CustomId;
    }

    public static bool MuxOn(MaskSet m) => m.Xray is { Enabled: true, Mux.Enabled: true };
    public static bool XrayFragmentOn(MaskSet m) => m.Xray is { Enabled: true, Fragment.Enabled: true };
    public static bool SingboxFragmentOn(MaskSet m) => m.Singbox is { Enabled: true };

    /// The global set after the controls changed; CUSTOM keeps the current section.
    public static MaskSet ComposeGlobal(MaskSet current, string wireguard, bool mux, string xmux, bool xrayFragment, bool singboxFragment, string desync = CustomId)
    {
        WireGuardMasking? wg = wireguard == CustomId ? current.WireGuard : wireguard == NoneId ? null : PresetOf(wireguard)?.Masking.WireGuard;
        var cx = current.Xray is { Enabled: true } ? current.Xray : new XrayShaping();
        Xmux? xmuxSection = xmux == CustomId ? cx.Xmux : xmux == NoneId ? null : PresetOf(xmux)?.Masking.Xray?.Xmux;
        MuxCool? muxSection = mux ? (cx.Mux is { Enabled: true } ? cx.Mux : new MuxCool()) : null;
        XrayFragment? fragment = xrayFragment ? (cx.Fragment is { Enabled: true } ? cx.Fragment : new XrayFragment()) : null;
        DesyncSection? desyncSection = desync == CustomId ? cx.Desync : desync == NoneId ? null : PresetOf(desync)?.Masking.Xray?.Desync;
        XrayShaping? xray = new XrayShaping { Mux = muxSection, Xmux = xmuxSection, Fragment = fragment, Desync = desyncSection };
        if (xray.Mux is null && xray.Xmux is null && xray.Fragment is null && xray.Desync is null) xray = null;
        SingboxFragment? singbox = singboxFragment ? (current.Singbox is { Enabled: true } ? current.Singbox : new SingboxFragment()) : null;
        return new MaskSet { WireGuard = wg, Xray = xray, Singbox = singbox };
    }

    /// (choice id, title) for one server: inherit, off, then the presets that fit its protocol.
    public static List<(string Id, string Title)> ServerChoices(string protocol)
    {
        protocol = protocol.ToLowerInvariant();
        var result = new List<(string, string)> { ("inherit", "Как в общих"), ("off", "Выключить") };
        foreach (var preset in Presets.All())
        {
            var m = preset.Masking;
            bool fits = (protocol is "wireguard" or "awg" && m.WireGuard is not null) || (ServerShape.XrayProtocols.Contains(protocol) && m.Xray is not null)
                || (!(protocol is "wireguard" or "awg" or "hy2" or "hysteria2") && !ServerShape.XrayProtocols.Contains(protocol) && m.Singbox is not null);
            if (fits) result.Add((preset.Id, preset.Title));
        }
        return result;
    }

    public static MaskingSettings WithOverride(MaskingSettings settings, IEnumerable<string> nodeIds, string choiceId)
    {
        var overrides = new Dictionary<string, MaskingOverride>(settings.Overrides);
        foreach (var id in nodeIds)
        {
            if (choiceId == "inherit") overrides.Remove(id);
            else if (choiceId == "off") overrides[id] = MaskingOverride.Off;
            else overrides[id] = new MaskingOverride(OverrideKind.Custom, (PresetOf(choiceId) ?? throw new ArgumentException($"unknown masking choice: {choiceId}")).Masking);
        }
        return settings with { OverridesMap = overrides };
    }

    public static string OverrideLabel(MaskingOverride o)
    {
        if (o.Kind == OverrideKind.Inherit) return "Как в общих";
        if (o.Kind == OverrideKind.Off) return "Выключена";
        return Presets.All().FirstOrDefault(p => p.Masking == o.Content)?.Title ?? "Своя";
    }
}
