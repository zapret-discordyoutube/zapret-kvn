using System.Text;
namespace Kvn.Zapret;

public enum Transport { Tcp, Udp }

/// A strategy is only the `--lua-desync=` body of a winws2 profile; where it is applied (IP, transport, ports) comes from the endpoint.
public sealed class Strategy(string strategyId, Transport transport, string name, IReadOnlyList<string> args, string description = "", IReadOnlyList<string>? blobDependencies = null, string author = "", string label = "") : IEquatable<Strategy>
{
    public string StrategyId { get; } = strategyId; public Transport Transport { get; } = transport; public string Name { get; } = name; public IReadOnlyList<string> Args { get; } = args;
    public string Description { get; } = description; public IReadOnlyList<string> BlobDependencies { get; } = blobDependencies ?? Array.Empty<string>(); public string Author { get; } = author; public string Label { get; } = label;
    public string LabelTitle => Strategies.LabelTitles.TryGetValue(Label, out var t) ? t : Label;
    public bool IsPass => Args.SequenceEqual(Strategies.PassArgs);
    public string SearchHaystack => string.Join(" ", new[] { StrategyId, Name, Description, Author, Label }.Concat(Args)).ToLowerInvariant();
    // Value equality like the frozen dataclass: the same strategy asked twice is the same plan.
    public bool Equals(Strategy? o) => o is not null && StrategyId == o.StrategyId && Transport == o.Transport && Name == o.Name && Description == o.Description && Author == o.Author && Label == o.Label && Args.SequenceEqual(o.Args) && BlobDependencies.SequenceEqual(o.BlobDependencies);
    public override bool Equals(object? o) => Equals(o as Strategy);
    public override int GetHashCode() { var h = new HashCode(); h.Add(StrategyId); h.Add(Transport); foreach (var a in Args) h.Add(a); return h.ToHashCode(); }
}

/// Port of `engines/zapret/strategies.py`: strategy catalogs (the vendored upstream `<transport>.txt` plus local `<transport>.local.txt` overrides under `zapret/strategy_catalogs/winws2`)
/// and the strategy chosen for the selected server.
public static class Strategies
{
    public const string CustomId = "custom";
    public static readonly string[] Labels = { "recommended", "stable", "stock", "game", "experimental", "caution" };
    public static readonly IReadOnlyDictionary<string, string> LabelTitles = new Dictionary<string, string> { ["recommended"] = "Рекомендуется", ["stable"] = "Стабильная", ["stock"] = "Штатная", ["game"] = "Для игр", ["experimental"] = "Экспериментальная", ["caution"] = "Осторожно" };
    public static readonly string[] PassArgs = { "--lua-desync=pass" };
    /// Arguments a strategy may hold. They act inside the one profile they are placed in; profile separators, filters, capture and blob definitions belong to the app.
    public static readonly string[] AllowedPrefixes = { "--lua-desync=", "--payload=", "--out-range=", "--in-range=" };
    public static readonly IReadOnlyDictionary<string, string> DefaultStrategies = new Dictionary<string, string> { ["tcp"] = "alt9", ["quic"] = "general_bf_32", ["wireguard"] = "general_bf_32" };

    public static Strategy Pass(Transport transport) => new("pass", transport, "не трогать", PassArgs);

    /// Strategy lines: see AllowedPrefixes; `#` starts a comment.
    public static IReadOnlyList<string> ValidateCustom(string? text)
    {
        var args = new List<string>();
        foreach (var raw in SplitLines(text ?? ""))
        {
            var line = raw.Trim(); if (line.Length == 0 || line.StartsWith('#')) continue;
            var prefix = AllowedPrefixes.FirstOrDefault(p => line.StartsWith(p, StringComparison.Ordinal)) ?? "";
            if (prefix.Length == 0 || line[prefix.Length..].Trim().Length == 0 || line.Any(char.IsWhiteSpace)) throw new ArgumentException("Разрешены только строки --lua-desync=, --payload=, --out-range=, --in-range= и комментарии");
            args.Add(line);
        }
        if (!args.Any(a => a.StartsWith("--lua-desync=", StringComparison.Ordinal))) throw new ArgumentException("Стратегия не содержит ни одной строки --lua-desync");
        return args;
    }

    static IEnumerable<string> SplitLines(string text) => Kvn.Import.LinkParser.SplitLines(text);

    static Strategy Entry(string id, Transport transport, Dictionary<string, string> meta, IReadOnlyList<string> args)
    {
        // `blobs =` metadata is incomplete upstream, so declared names are only a hint: the authoritative set comes from the arguments themselves.
        var dependencies = new List<string>();
        foreach (var n in meta.GetValueOrDefault("blobs", "").Split(',').Select(x => x.Trim())) if (n.Length > 0 && !Blobs.Builtin.Contains(n) && !n.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && !dependencies.Contains(n)) dependencies.Add(n);
        foreach (var n in Blobs.BlobNamesIn(args)) if (!dependencies.Contains(n)) dependencies.Add(n);
        return new Strategy(id, transport, meta.GetValueOrDefault("name", id), args, meta.GetValueOrDefault("description", ""), dependencies, meta.GetValueOrDefault("author", ""), meta.GetValueOrDefault("label", "").Trim().ToLowerInvariant());
    }

    /// `[id]` sections of `key = value` metadata and `--lua-desync` lines.
    public static Dictionary<string, Strategy> ParseCatalog(string path, Transport transport, Action<string>? warn = null)
    {
        var result = new Dictionary<string, Strategy>(); if (!File.Exists(path)) return result;
        var sections = new List<(string Id, Dictionary<string, string> Meta, List<string> Lines)>();
        foreach (var raw in SplitLines(File.ReadAllText(path, new UTF8Encoding(false))))
        {
            var line = raw.Trim(); if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) sections.Add((line[1..^1].Trim(), new(), new()));
            else if (sections.Count == 0) continue;
            else if (line.StartsWith("--")) sections[^1].Lines.Add(line);
            else if (line.Contains('=')) { int eq = line.IndexOf('='); sections[^1].Meta[line[..eq].Trim().ToLowerInvariant()] = line[(eq + 1)..].Trim(); }
        }
        var rejected = new List<string>();
        foreach (var (id, meta, lines) in sections)
        {
            if (id.Length == 0 || lines.Count == 0) continue;
            IReadOnlyList<string> args; try { args = ValidateCustom(string.Join("\n", lines)); } catch (ArgumentException e) { rejected.Add($"{id}: {e.Message}"); continue; }
            result[id] = Entry(id, transport, meta, args);
        }
        if (rejected.Count > 0) warn?.Invoke($"Каталог {Path.GetFileName(path)}: пропущено записей — {rejected.Count} ({string.Join("; ", rejected.Take(5))})");
        return result;
    }

    /// The merged catalog of one transport: the vendored upstream first, local overrides second.
    public static IReadOnlyDictionary<string, Strategy> LoadCatalog(string zapretDirectory, Transport transport, Action<string>? warn = null)
    {
        var root = Path.Combine(zapretDirectory, "strategy_catalogs", "winws2"); var name = transport == Transport.Tcp ? "tcp" : "udp"; var merged = new Dictionary<string, Strategy>();
        foreach (var file in new[] { $"{name}.txt", $"{name}.local.txt" }) foreach (var (k, v) in ParseCatalog(Path.Combine(root, file), transport, warn)) merged[k] = v;
        return merged;
    }

    /// The strategy the user picked for a server kind (whether on or off). Throws ArgumentException for an own strategy that does not validate or an id missing from the catalog.
    public static Strategy Chosen(string zapretDirectory, ZapretTargetSettings settings, string kind)
    {
        var transport = kind == "tcp" ? Transport.Tcp : Transport.Udp; var id = settings.StrategyId(kind);
        if (id == CustomId) return new Strategy(CustomId, transport, "своя стратегия", ValidateCustom(settings.CustomArgs(kind)));
        return LoadCatalog(zapretDirectory, transport).TryGetValue(id, out var entry) ? entry : throw new ArgumentException($"Стратегия «{id}» не найдена в каталоге");
    }

    /// What winws2 does with the selected server's own packets: bypass on = the chosen strategy; bypass off and a UDP server = `pass` (preset fakes must not reach a QUIC or
    /// WireGuard tunnel); bypass off and a TCP server = null (no own rule, the preset decides).
    public static Strategy? ForServer(string zapretDirectory, ZapretTargetSettings settings, ServerEndpoint endpoint)
    {
        if (settings.Enabled(endpoint.Kind)) return Chosen(zapretDirectory, settings, endpoint.Kind);
        return endpoint.Transport == Transport.Udp ? Pass(Transport.Udp) : null;
    }
}

/// Per server kind: bypass on/off and the strategy used for it. The rule follows the currently selected server. Only choices are stored, never resolved addresses.
public sealed record ZapretTargetSettings
{
    public bool TcpProxyEnabled { get; init; } = true; public bool QuicProxyEnabled { get; init; } public bool WireguardEnabled { get; init; }
    public string TcpStrategyId { get; init; } = Strategies.DefaultStrategies["tcp"]; public string QuicStrategyId { get; init; } = Strategies.DefaultStrategies["quic"]; public string WireguardStrategyId { get; init; } = Strategies.DefaultStrategies["wireguard"];
    public string TcpCustomArgs { get; init; } = ""; public string QuicCustomArgs { get; init; } = ""; public string WireguardCustomArgs { get; init; } = "";

    public bool Enabled(string kind) => kind switch { "tcp" => TcpProxyEnabled, "quic" => QuicProxyEnabled, "wireguard" => WireguardEnabled, _ => throw new ArgumentException(kind) };
    public string StrategyId(string kind) { var v = kind switch { "tcp" => TcpStrategyId, "quic" => QuicStrategyId, "wireguard" => WireguardStrategyId, _ => throw new ArgumentException(kind) }; return v.Length > 0 ? v : Strategies.DefaultStrategies[kind]; }
    public string CustomArgs(string kind) => kind switch { "tcp" => TcpCustomArgs, "quic" => QuicCustomArgs, "wireguard" => WireguardCustomArgs, _ => throw new ArgumentException(kind) };
    /// A copy with one kind replaced; the other kinds stay untouched.
    public ZapretTargetSettings WithKind(string kind, bool enabled, string strategyId, string customArgs)
    {
        var id = strategyId.Length > 0 ? strategyId : Strategies.DefaultStrategies[kind];
        return kind switch { "tcp" => this with { TcpProxyEnabled = enabled, TcpStrategyId = id, TcpCustomArgs = customArgs }, "quic" => this with { QuicProxyEnabled = enabled, QuicStrategyId = id, QuicCustomArgs = customArgs }, "wireguard" => this with { WireguardEnabled = enabled, WireguardStrategyId = id, WireguardCustomArgs = customArgs }, _ => throw new ArgumentException(kind) };
    }
}
