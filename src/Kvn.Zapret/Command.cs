using System.Net;
namespace Kvn.Zapret;

/// What winws2 does with the packets of one resolved VPN server.
public sealed record ServerRule(ResolvedEndpoint Target, Strategy Strategy)
{
    public string Describe() => $"{Target.Endpoint.Transport.ToString().ToUpperInvariant()} {Target.Endpoint.PortFilter}; {Strategy.Name}; {string.Join(", ", Target.Ips)}";
    public bool Equals(ServerRule? o) => o is not null && Target.Endpoint.Equals(o.Target.Endpoint) && Target.Ips.SequenceEqual(o.Target.Ips) && Strategy.Equals(o.Strategy);
    public override int GetHashCode() => HashCode.Combine(Target.Endpoint, Strategy);
}

/// The winws2 command line: a preset plus, optionally, one rule for the VPN server. Pure functions (port of `engines/zapret/command.py`), so the exact argument order can be tested directly.
public static class Command
{
    public const string ServerProfileName = "--name=ZapretKVN: выбранный сервер", PoolProfileName = "--name=ZapretKVN: серверы набора";
    static readonly string[] CoreLua = { "--lua-init=@lua/zapret-lib.lua", "--lua-init=@lua/zapret-antidpi.lua" };
    // The first argument with one of these prefixes opens winws2's profile list; everything before it is global (lua, blobs, capture filters).
    static readonly string[] ProfilePrefixes = { "--filter-", "--hostlist", "--import", "--in-range", "--ipset", "--lua-desync", "--name", "--out-range", "--payload", "--skip", "--template" };
    static readonly string[] IncludeLists = { "--hostlist=", "--ipset=" }, ExcludeLists = { "--hostlist-exclude=", "--ipset-exclude=" };

    static bool IsSeparator(string a) => a == "--new" || a.StartsWith("--new=", StringComparison.Ordinal);
    static bool StartsWithAny(string a, IEnumerable<string> prefixes) => prefixes.Any(p => a.StartsWith(p, StringComparison.Ordinal));
    static int FirstProfile(IReadOnlyList<string> args, bool withSeparators) { for (int i = 0; i < args.Count; i++) if ((withSeparators && IsSeparator(args[i])) || StartsWithAny(args[i], ProfilePrefixes)) return i; return args.Count; }
    static bool LoadsLua(List<string> global, string init) { var file = init[(init.LastIndexOf('/') + 1)..]; return global.Any(a => a.StartsWith("--lua-init=", StringComparison.Ordinal) && a.Contains(file, StringComparison.Ordinal)); }

    /// One `--wf-<transport>-out=` covering the preset's ports and the server's.
    static void MergeCaptureFilter(List<string> global, string transport, string ports)
    {
        var prefix = $"--wf-{transport}-out="; var indexes = Enumerable.Range(0, global.Count).Where(i => global[i].StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (indexes.Count == 0) { global.Add(prefix + ports); return; }
        var values = indexes.Select(i => global[i][prefix.Length..]).ToList(); string merged;
        if (values.Contains("*")) merged = "*";
        else merged = string.Join(",", $"{string.Join(",", values)},{ports}".Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).Distinct());
        global[indexes[0]] = prefix + merged; for (int i = indexes.Count - 1; i >= 1; i--) global.RemoveAt(indexes[i]);
    }

    static List<string> SortedIps(IEnumerable<string> values) => values.Select(v => IPAddress.Parse(v)).Select(ip => (ver: ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 4 : 6, text: ip.ToString())).Distinct().OrderBy(x => x.ver).ThenBy(x => x.text, StringComparer.Ordinal).Select(x => x.text).ToList();
    static string MergedPorts(IEnumerable<ServerEndpoint> endpoints) => string.Join(",", endpoints.SelectMany(e => e.Ports).Distinct().OrderBy(t => int.Parse(t.Split('-')[0])));

    /// Preset arguments without list files that are not on disk. winws2 refuses to start on a single missing `--hostlist`/`--ipset` file, and with it the VPN-server rule that rides on the
    /// same process. A missing exclusion list is simply dropped; a missing inclusion list is dropped too, but a profile left with no inclusion list at all would start matching all traffic,
    /// so such a profile is dropped whole. Returns the arguments and a note per dropped item.
    public static (List<string> Args, List<string> Notes) DropMissingLists(IReadOnlyList<string> presetArgs, Func<string, bool> exists)
    {
        int first = FirstProfile(presetArgs, true); var profiles = new List<(string? Sep, List<string> Args)> { (null, new()) };
        foreach (var arg in presetArgs.Skip(first)) { if (IsSeparator(arg)) profiles.Add((arg, new())); else profiles[^1].Args.Add(arg); }
        static string PathOf(string arg) => arg[(arg.IndexOf('=') + 1)..];
        var result = presetArgs.Take(first).ToList(); var notes = new List<string>(); int keptProfiles = 0, number = 0;
        foreach (var (sep, profile) in profiles)
        {
            number++;
            if (sep is null && profile.Count == 0) continue;
            var lists = profile.Where(a => StartsWithAny(a, IncludeLists)).ToList();
            if (lists.Count > 0 && !lists.Any(a => exists(PathOf(a))))
            {
                var name = profile.Where(a => a.StartsWith("--name=", StringComparison.Ordinal)).Select(PathOf).FirstOrDefault() ?? $"№{number}";
                notes.Add($"профиль {name} пропущен: нет {string.Join(", ", lists.Select(PathOf))}"); continue;
            }
            var kept = new List<string>();
            foreach (var arg in profile)
            {
                if (StartsWithAny(arg, IncludeLists.Concat(ExcludeLists)) && !exists(PathOf(arg))) { notes.Add($"нет файла {PathOf(arg)}: {arg[..arg.IndexOf('=')]} пропущен"); continue; }
                kept.Add(arg);
            }
            if (keptProfiles > 0) result.Add(sep ?? "--new");
            result.AddRange(kept); keptProfiles++;
        }
        return (result, notes);
    }

    /// Preset arguments with the server rule as the very first profile. winws2 applies the first matching profile, so the server's exact IP/transport/port rule placed first wins over any
    /// broad preset profile. The preset list itself is never modified. `pool` = the other servers of the running pool: their rules follow the selected server's profile, one profile per
    /// transport and strategy (IPs and ports merged), so switching to any of them needs no winws2 restart and therefore no tunnel stop.
    public static List<string> BuildArguments(IReadOnlyList<string> presetArgs, ServerRule? rule, IReadOnlyList<ServerRule>? pool = null, string zapretDirectory = "", Action<string>? warn = null)
    {
        if (rule is null || rule.Target.Ips.Count == 0) return presetArgs.ToList();
        var groups = new List<((string Transport, Strategy Strategy) Key, List<ServerRule> Members)>();
        foreach (var item in new[] { rule }.Concat(pool ?? Array.Empty<ServerRule>()))
        {
            if (item is null || item.Target.Ips.Count == 0) continue;
            var key = (item.Target.Endpoint.Transport == Transport.Tcp ? "tcp" : "udp", item.Strategy); var g = groups.FirstOrDefault(x => x.Key.Transport == key.Item1 && x.Key.Strategy.Equals(key.Strategy));
            if (g.Members is null) groups.Add((key, new() { item })); else g.Members.Add(item);
        }
        int first = FirstProfile(presetArgs, true); var global = presetArgs.Take(first).ToList(); var profiles = presetArgs.Skip(first).ToList();
        foreach (var init in CoreLua.Reverse()) if (!LoadsLua(global, init)) global.Insert(0, init);
        var serverProfiles = new List<string>(); int index = 0;
        foreach (var ((transport, strategy), members) in groups)
        {
            // Extension lua builds on the core API, so it loads after the last lua-init.
            int luaTail = Enumerable.Range(0, global.Count).Where(i => global[i].StartsWith("--lua-init=", StringComparison.Ordinal)).DefaultIfEmpty(-1).Max();
            foreach (var init in Blobs.LuaInitArguments(strategy.Args, zapretDirectory).Reverse()) if (!LoadsLua(global, init)) global.Insert(luaTail + 1, init);
            foreach (var definition in Blobs.BlobArguments(strategy.BlobDependencies)) { var name = definition["--blob=".Length..].Split(':', 2)[0]; if (!global.Any(a => a.StartsWith($"--blob={name}:", StringComparison.Ordinal))) global.Add(definition); }
            var unresolved = Blobs.UnresolvedBlobNames(strategy.BlobDependencies); if (unresolved.Count > 0) warn?.Invoke($"Стратегия {strategy.StrategyId} ссылается на неизвестные блобы: {string.Join(", ", unresolved)}");
            var ports = MergedPorts(members.Select(m => m.Target.Endpoint)); MergeCaptureFilter(global, transport, ports);
            if (serverProfiles.Count > 0) serverProfiles.Add("--new");
            serverProfiles.AddRange(new[] { index == 0 ? ServerProfileName : PoolProfileName, $"--filter-{transport}={ports}", "--ipset-ip=" + string.Join(",", SortedIps(members.SelectMany(m => m.Target.Ips))) });
            serverProfiles.AddRange(strategy.Args); index++;
        }
        var separator = profiles.Count > 0 ? new[] { "--new" } : Array.Empty<string>();
        return global.Concat(serverProfiles).Concat(separator).Concat(profiles).ToList();
    }
}
