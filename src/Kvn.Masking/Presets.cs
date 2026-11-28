namespace Kvn.Masking;

public enum PresetGroup { WireGuard = 0, Xray = 1, Experiment = 2 }
public sealed record Preset(string Id, PresetGroup Group, string Title, string Note, MaskSet Masking);

/// Named starting points, identical to Android `MaskingPresets`. Every number stays editable; the tester tries several of them on the user's own network. Group order = expected benefit. Port of `masking/presets.py`.
public static class Presets
{
    public static Preset WireGuardDns(string domain = "yandex.ru")
    {
        var chain = WireGuardRules.DnsChain(domain) ?? throw new ArgumentException("preset domain must be valid");
        return new("wg-dns", PresetGroup.WireGuard, "Плановый DNS", $"Перед рукопожатием уходит пакет, похожий на DNS-запрос к {domain}, и немного мусора. Работает и с обычным WireGuard-сервером.",
            new MaskSet { WireGuard = new WireGuardMasking { Jc = 3, Jmin = 10, Jmax = 30, Signatures = new Dictionary<string, string> { ["i1"] = chain } } });
    }

    public static readonly Preset WireGuardMoreJunk = new("wg-more-junk", PresetGroup.WireGuard, "Больше мусора", "Больше мусорных пакетов разного размера перед рукопожатием. Каждый меньше MTU, чтобы не дробиться.",
        new MaskSet { WireGuard = new WireGuardMasking { Jc = 6, Jmin = 40, Jmax = 80 } });
    public static readonly Preset WireGuardJunkOnly = new("wg-junk-only", PresetGroup.WireGuard, "Только junk", "Только мусорные пакеты, без сигнатурного I1: для сетей, где пакет под DNS отбрасывают.",
        new MaskSet { WireGuard = new WireGuardMasking { Jc = 3, Jmin = 10, Jmax = 30 } });
    public static readonly Preset XrayMux = new("xray-mux", PresetGroup.Xray, "Mux (VLESS, VMess, Trojan по TCP)", "Много запросов идут в нескольких долгих соединениях: меньше рукопожатий подряд. QUIC в mux отклоняется, приложения перейдут на TCP.",
        new MaskSet { Xray = new XrayShaping { Mux = new MuxCool() } });
    public static readonly Preset XmuxCoreDefault = new("xmux-default", PresetGroup.Xray, "XHTTP: как в ядре", "Значения самого Xray: 3 соединения, смена после 600-900 запросов или 30-50 минут.",
        new MaskSet { Xray = new XrayShaping { Xmux = new Xmux() } });
    public static readonly Preset XmuxRotate = new("xmux-rotate", PresetGroup.Xray, "XHTTP: частая смена", "Соединения живут недолго и несут мало данных: против заморозки соединения после ~16-30 КБ.",
        new MaskSet { Xray = new XrayShaping { Xmux = new Xmux { MaxConcurrency = new Span(16, 32), CMaxReuseTimes = new Span(8, 16), HMaxRequestTimes = new Span(60, 120), HMaxReusableSecs = new Span(60, 120) } } });
    public static readonly Preset XmuxFew = new("xmux-few", PresetGroup.Xray, "XHTTP: мало соединений", "Два долгих соединения: меньше рукопожатий подряд, но каждое несёт больше данных.",
        new MaskSet { Xray = new XrayShaping { Xmux = new Xmux { MaxConnections = Span.Of(2), HMaxReusableSecs = new Span(1800, 3000) } } });
    public static readonly Preset XrayFragmentPreset = new("xray-fragment", PresetGroup.Experiment, "Фрагментация TLS (Xray)", "Эксперимент. Первый пакет TLS режется на куски с паузами. Помогает против блокировки по имени сайта, но не против заморозки соединения.",
        new MaskSet { Xray = new XrayShaping { Fragment = new XrayFragment() } });
    public static readonly Preset SingboxFragmentPreset = new("singbox-fragment", PresetGroup.Experiment, "Фрагментация TLS (AnyTLS, HTTP, ShadowTLS)", "Эксперимент. То же для протоколов sing-box. На REALITY не действует.",
        new MaskSet { Singbox = new SingboxFragment() });

    /// Android's decoy presets differ by TTL; kept for the shared ids and the tests.
    public static Preset DesyncFakeTtl(int ttl) => new($"desync-fake-{ttl}", PresetGroup.Experiment, $"Обманка, TTL {ttl}", "Эксперимент. Перед настоящим первым пакетом уходит пакет-обманка с другим именем сайта.",
        new MaskSet { Xray = new XrayShaping { Desync = new DesyncSection { Method = "fake", FakeTtl = ttl } } });

    /// Windows decoy: sing-box `tls_spoof` over WinDivert. The decoy carries a wrong TCP sequence number, so the server drops it whatever the TTL.
    public static readonly Preset DesyncFake = new("desync-fake", PresetGroup.Experiment, "Обманка",
        "Эксперимент. Перед настоящим первым пакетом уходит пакет-обманка с другим именем сайта и неверным номером TCP: его видит фильтр, а сервер отбрасывает. Нужен драйвер WinDivert, на это время Zapret не трогает пакеты этого сервера.",
        new MaskSet { Xray = new XrayShaping { Desync = new DesyncSection { Method = "fake" } } });
    public static readonly Preset DesyncDisorder = new("desync-disorder", PresetGroup.Experiment, "Беспорядок пакетов",
        "Эксперимент. Начало первого пакета, с частью имени сайта, отправляется так, что теряется по пути, и уходит повторно после остального: фильтр видит куски не по порядку.",
        new MaskSet { Xray = new XrayShaping { Desync = new DesyncSection { Method = "disorder" } } });

    public static List<Preset> DesyncPresets() => new() { DesyncFake, DesyncDisorder };
    public static List<Preset> All() => new() { WireGuardDns(), WireGuardMoreJunk, WireGuardJunkOnly, XrayMux, XmuxCoreDefault, XmuxRotate, XmuxFew, XrayFragmentPreset, DesyncFake, DesyncDisorder, SingboxFragmentPreset };
}
