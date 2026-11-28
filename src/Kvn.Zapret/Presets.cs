using System.Text;
namespace Kvn.Zapret;

/// What a preset works on, read from its own arguments.
public sealed record PresetSummary(int Profiles = 0, string TcpPorts = "", string UdpPorts = "", IReadOnlyList<string>? Targets = null, bool CatchAll = false)
{
    public IReadOnlyList<string> TargetList => Targets ?? Array.Empty<string>();
    /// One line for a list row: targets first, then the rest.
    public string Short()
    {
        var parts = TargetList.Take(4).ToList(); if (TargetList.Count > 4) parts.Add($"ещё {TargetList.Count - 4}"); if (CatchAll) parts.Add("остальной трафик");
        return parts.Count > 0 ? string.Join(", ", parts) : "без целей";
    }
}

public sealed record PresetInfo(string Name, string Description, string Created, string Modified, int ArgCount, string FilePath, PresetSummary Summary);

/// Preset files: the user's own winws2 command lines under `zapret/presets`. A preset is a text file of winws2 arguments, one per line, with a `# Key:` comment header (name,
/// description, dates). It configures site bypass and runs on its own; the selected-server rule is added on top at launch time and never written into the file.
/// Port of `engines/zapret/presets.py`.
public sealed class Presets(string zapretDirectory)
{
    public const string DefaultName = "Default";
    static readonly string[] HeaderKeys = { "Preset", "Description", "Created", "Modified", "BuiltinVersion" }, RewrittenKeys = { "Preset", "Description", "Created", "Modified" }, TargetPrefixes = { "--hostlist=", "--ipset=", "--hostlist-domains=", "--ipset-ip=", "--filter-l7=" };
    static readonly Dictionary<string, string> TargetWords = new() { ["other"] = "прочие сайты", ["blacklist"] = "реестр блокировок", ["all"] = "общий IP-список", ["base"] = "", ["exclude"] = "" };
    public string Directory { get; } = Path.Combine(zapretDirectory, "presets");
    public string PathOf(string name) => Path.Combine(Directory, name + ".txt");
    static bool IsPresetFile(string path) => path.EndsWith(".txt", StringComparison.Ordinal) && !Path.GetFileName(path).StartsWith('_');
    static string Read(string path) => File.ReadAllText(path, new UTF8Encoding(false));

    /// `lists/ipset-discord.txt` → `discord`; `googlevideo.com` → `googlevideo`.
    static string TargetName(string raw)
    {
        var value = raw.Trim().Replace('\\', '/').ToLowerInvariant(); string name;
        if (value.Contains('/') || value.EndsWith(".txt")) { name = value[(value.LastIndexOf('/') + 1)..]; if (name.EndsWith(".txt")) name = name[..^4]; }
        else { var labels = value.Split('.', StringSplitOptions.RemoveEmptyEntries); name = labels.Length >= 2 ? labels[^2] : labels.Length > 0 ? labels[0] : ""; }   // a domain names its site: updates.discord.com → discord
        foreach (var p in new[] { "ipset-", "russia-" }) if (name.StartsWith(p)) name = name[p.Length..];
        foreach (var s in new[] { "-ipset_v6", "-ipset", "_v6", "-rtmps" }) if (name.EndsWith(s)) name = name[..^s.Length];
        name = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        return TargetWords.TryGetValue(name, out var word) ? word : name;
    }

    public static PresetSummary Summarize(IEnumerable<string> args)
    {
        var profiles = new List<List<string>> { new() }; var tcp = new List<string>(); var udp = new List<string>();
        foreach (var arg in args)
        {
            if (arg == "--new" || arg.StartsWith("--new=", StringComparison.Ordinal)) profiles.Add(new());
            else if (arg.StartsWith("--wf-tcp-out=", StringComparison.Ordinal)) tcp.Add(arg["--wf-tcp-out=".Length..]);
            else if (arg.StartsWith("--wf-udp-out=", StringComparison.Ordinal)) udp.Add(arg["--wf-udp-out=".Length..]);
            else profiles[^1].Add(arg);
        }
        var targets = new List<string>(); bool catchAll = false; int counted = 0;
        foreach (var profile in profiles)
        {
            if (!profile.Any(a => a.StartsWith("--filter-", StringComparison.Ordinal))) continue; counted++; bool named = false;
            foreach (var arg in profile)
            {
                var prefix = TargetPrefixes.FirstOrDefault(p => arg.StartsWith(p, StringComparison.Ordinal)); if (prefix is null) continue; named = true; if (prefix == "--ipset-ip=") continue;
                foreach (var value in arg[prefix.Length..].Split(',')) { var t = TargetName(value); if (t.Length > 1 && !targets.Contains(t)) targets.Add(t); }   // x.com / t.me read as noise
            }
            catchAll = catchAll || !named;
        }
        return new PresetSummary(counted, string.Join(",", tcp), string.Join(",", udp), targets, catchAll);
    }

    static List<string> ArgumentLines(string text) => Kvn.Import.LinkParser.SplitLines(text).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
    static Dictionary<string, string> Header(string text)
    {
        var meta = new Dictionary<string, string>();
        foreach (var raw in Kvn.Import.LinkParser.SplitLines(text).Take(15))
        {
            var line = raw.Trim(); if (line.Length == 0) continue; if (!line.StartsWith('#')) break;
            foreach (var key in HeaderKeys) { var prefix = $"# {key}:"; if (line.StartsWith(prefix, StringComparison.Ordinal)) { meta[key] = line[prefix.Length..].Trim(); break; } }
        }
        return meta;
    }
    PresetInfo Info(string path, string text) { var meta = Header(text); var args = ArgumentLines(text); return new(Path.GetFileNameWithoutExtension(path), meta.GetValueOrDefault("Description", ""), meta.GetValueOrDefault("Created", ""), meta.GetValueOrDefault("Modified", ""), args.Count, path, Summarize(args)); }

    public IReadOnlyList<string> List() => !System.IO.Directory.Exists(Directory) ? Array.Empty<string>() : System.IO.Directory.GetFiles(Directory).Where(IsPresetFile).Select(Path.GetFileNameWithoutExtension).Select(n => n!).OrderBy(n => n, StringComparer.Ordinal).ToList();
    public IReadOnlyList<PresetInfo> ListInfos()
    {
        var result = new List<PresetInfo>(); if (!System.IO.Directory.Exists(Directory)) return result;
        foreach (var path in System.IO.Directory.GetFiles(Directory).OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal)) { if (!IsPresetFile(path)) continue; try { result.Add(Info(path, Read(path))); } catch (IOException) { } }   // one unreadable file must not take the page down
        return result;
    }
    public string Default() => File.Exists(PathOf(DefaultName)) ? DefaultName : List().FirstOrDefault() ?? "";
    public string ReadText(string name) => File.Exists(PathOf(name)) ? Read(PathOf(name)) : "";
    public IReadOnlyList<string> Arguments(string name) => ArgumentLines(Read(PathOf(name)));

    /// Writes a preset, refreshing its header and keeping the creation date.
    public PresetInfo Save(string name, string content, string description = "")
    {
        var path = PathOf(name); System.IO.Directory.CreateDirectory(Directory);
        var created = File.Exists(path) ? Header(Read(path)).GetValueOrDefault("Created", "") : ""; var now = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
        var body = Kvn.Import.LinkParser.SplitLines(content).Where(l => !RewrittenKeys.Any(k => l.Trim().StartsWith($"# {k}:", StringComparison.Ordinal))).ToList();
        while (body.Count > 0 && body[0].Trim().Length == 0) body.RemoveAt(0);
        var text = $"# Preset: {name}\n# Description: {description}\n# Created: {(created.Length > 0 ? created : now)}\n# Modified: {now}\n\n" + string.Join("\n", body) + "\n";
        File.WriteAllText(path, text, new UTF8Encoding(false)); return Info(path, text);
    }

    public PresetInfo? Rename(string oldName, string newName)
    {
        var oldPath = PathOf(oldName); var newPath = PathOf(newName); if (!File.Exists(oldPath) || File.Exists(newPath)) return null;
        var text = Read(oldPath); int at = text.IndexOf($"# Preset: {oldName}", StringComparison.Ordinal); if (at >= 0) text = text[..at] + $"# Preset: {newName}" + text[(at + $"# Preset: {oldName}".Length)..];
        File.WriteAllText(newPath, text, new UTF8Encoding(false)); File.Delete(oldPath); return Info(newPath, text);
    }
    public bool Delete(string name) { var p = PathOf(name); if (!File.Exists(p)) return false; File.Delete(p); return true; }

    /// Copies a preset file in, numbering the name on conflicts.
    public PresetInfo? Import(string source)
    {
        if (!File.Exists(source)) return null; System.IO.Directory.CreateDirectory(Directory); var stem = Path.GetFileNameWithoutExtension(source); var target = PathOf(stem); int counter = 1;
        while (File.Exists(target)) target = PathOf($"{stem} ({counter++})");
        File.Copy(source, target); return Info(target, Read(target));
    }
}
