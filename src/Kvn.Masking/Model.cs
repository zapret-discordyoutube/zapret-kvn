namespace Kvn.Masking;

/// A number or an inclusive range as Xray writes it: "16" or "8-16"; never negative (port of `masking/model.py`).
public readonly record struct Span
{
    public int Start { get; }
    public int End { get; }
    public Span(int start, int end) { if (start < 0 || start > end) throw new ArgumentException("invalid range"); Start = start; End = end; }
    public static Span Of(int value) => new(value, value);
    public static Span? Parse(string? text)
    {
        var parts = (text ?? "").Trim().Split('-').Select(p => p.Trim()).ToArray();
        if (parts.Length == 0 || parts.Length > 2 || parts.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit))) return null;
        if (!int.TryParse(parts[0], out var start) || !int.TryParse(parts[^1], out var end)) return null;
        return start <= end ? new Span(start, end) : null;
    }
    public override string ToString() => Start == End ? Start.ToString() : $"{Start}-{End}";
}

/// Junk packets and I1-I5: sent by the initiator only, so they work with a plain WireGuard server. H1-H4 / S1-S4 are deliberately absent: they must equal the server's values.
public sealed record WireGuardMasking
{
    public bool Enabled { get; init; } = true;
    public long? Jc { get; init; }
    public long? Jmin { get; init; }
    public long? Jmax { get; init; }
    public IReadOnlyDictionary<string, string> Signatures { get; init; } = new Dictionary<string, string>();
    public bool HasJunk => Jc is not null || Jmin is not null || Jmax is not null;
    public bool Equals(WireGuardMasking? other) => other is not null && Enabled == other.Enabled && Jc == other.Jc && Jmin == other.Jmin && Jmax == other.Jmax
        && Signatures.Count == other.Signatures.Count && Signatures.All(kv => other.Signatures.TryGetValue(kv.Key, out var v) && v == kv.Value);
    public override int GetHashCode() => HashCode.Combine(Enabled, Jc, Jmin, Jmax, Signatures.Count);
}

public sealed record MuxCool { public bool Enabled { get; init; } = true; public long Concurrency { get; init; } = 8; public long XudpConcurrency { get; init; } = 16; public string XudpProxyUdp443 { get; init; } = "reject"; }

public sealed record Xmux
{
    public Span? MaxConcurrency { get; init; }
    public Span? MaxConnections { get; init; }
    public Span? CMaxReuseTimes { get; init; }
    public Span? HMaxRequestTimes { get; init; }
    public Span? HMaxReusableSecs { get; init; }
    public long? HKeepAlivePeriod { get; init; }
}

public sealed record XrayFragment { public bool Enabled { get; init; } = true; public string Packets { get; init; } = "tlshello"; public Span Length { get; init; } = new(100, 200); public Span Delay { get; init; } = new(10, 20); public Span? MaxSplit { get; init; } }

/// Packet tricks on the TCP socket to the VPN server: fake | disorder | split | oob.
public sealed record DesyncSection { public bool Enabled { get; init; } = true; public string Method { get; init; } = "fake"; public string SplitAt { get; init; } = "sni"; public long FakeTtl { get; init; } = 3; public string FakeSni { get; init; } = "vk.com"; }

public sealed record XrayShaping { public bool Enabled { get; init; } = true; public MuxCool? Mux { get; init; } public Xmux? Xmux { get; init; } public XrayFragment? Fragment { get; init; } public DesyncSection? Desync { get; init; } }

public sealed record SingboxFragment { public bool Enabled { get; init; } = true; public bool Fragment { get; init; } = true; public bool RecordFragment { get; init; } public long? FallbackDelayMs { get; init; } }

public sealed record MaskSet
{
    public WireGuardMasking? WireGuard { get; init; }
    public XrayShaping? Xray { get; init; }
    public SingboxFragment? Singbox { get; init; }
    public bool IsEmpty => WireGuard is null && Xray is null && Singbox is null;
    public static readonly MaskSet None = new();
}

public enum OverrideKind { Inherit, Off, Custom }
public sealed record MaskingOverride(OverrideKind Kind = OverrideKind.Inherit, MaskSet? Masking = null)
{
    public static readonly MaskingOverride Inherit = new(), Off = new(OverrideKind.Off);
    public MaskSet Content => Masking ?? MaskSet.None;
}

public sealed record MaskingSettings(bool Enabled = false, MaskSet? GlobalMasking = null, IReadOnlyDictionary<string, MaskingOverride>? OverridesMap = null)
{
    public MaskSet Global => GlobalMasking ?? MaskSet.None;
    public IReadOnlyDictionary<string, MaskingOverride> Overrides => OverridesMap ?? new Dictionary<string, MaskingOverride>();
    public MaskingOverride OverrideFor(string? serverKey) => !string.IsNullOrEmpty(serverKey) && Overrides.TryGetValue(serverKey, out var o) ? o : MaskingOverride.Inherit;
    /// The settings one "Подбор" step runs with: `value` for `serverKey` only, never stored. With the master switch off every other server stays unmasked.
    public MaskingSettings WithTrial(string serverKey, MaskingOverride value)
    {
        if (Enabled) { var merged = new Dictionary<string, MaskingOverride>(Overrides) { [serverKey] = value }; return new MaskingSettings(true, Global, merged); }
        return new MaskingSettings(true, MaskSet.None, new Dictionary<string, MaskingOverride> { [serverKey] = value });
    }
    public static readonly MaskingSettings Off = new();
}

public enum MaskCore { Xray, Amnezia, Hysteria, Singbox }

public sealed record ServerShape(MaskCore Core, string Protocol, string? Network = null, string? Security = null, string? Flow = null)
{
    static readonly HashSet<string> Multiplexed = new() { "xhttp", "splithttp", "grpc", "h2", "http" };
    static readonly HashSet<string> TcpStreams = new() { "tcp", "raw", "ws", "httpupgrade", "xhttp", "splithttp", "grpc", "h2", "http" };
    public static readonly HashSet<string> XrayProtocols = new() { "vless", "vmess", "trojan" };
    public bool IsVision => !string.IsNullOrEmpty(Flow) && Flow.StartsWith("xtls-rprx-vision", StringComparison.Ordinal);
    public bool IsMultiplexedTransport => Network is not null && Multiplexed.Contains(Network);
    public bool IsXhttp => Network is "xhttp" or "splithttp";
    public bool IsTcpStream => Network is null || TcpStreams.Contains(Network);
}

/// A validation finding; `Message` is shown to the user as is (Russian UI).
public sealed record Problem(string Field, string Message, bool Error = true)
{
    public static List<Problem> Errors(IEnumerable<Problem> problems) => problems.Where(p => p.Error).ToList();
}
