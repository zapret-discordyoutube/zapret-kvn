using System.Text.Json.Nodes;
namespace Kvn.Services;

/// What the person picked for each server (`EntryPick`), and the line «Автоматически» worked through last. Kept in a file of its own: the stored lines and the chosen line are not touched, so a version or a service that goes back to the old list finds everything as it was.
/// While nothing is written for a server, the line chosen before the lists were folded counts as picked by hand: there is nothing to carry over and nothing to lose. The same rules and cases as Android `EntryPicks`.
public sealed class EntryPicks(string? file = null)
{
    readonly object _gate = new(); Dictionary<string, (EntryPick Pick, bool Said, string Last)> _all = Load(file);

    /// `chosen`: the line the program is set to now.
    public EntryPick Of(FoldServer server, string chosen) { lock (_gate) return _all.TryGetValue(server.Key, out var kept) && kept.Said ? kept.Pick : server.Lines.Any(l => l.Id == chosen) ? ServerFold.KeepLine(server, chosen) : EntryPick.Automatic; }
    /// The line the server worked through before («Автоматически» keeps it while nothing speaks against it).
    public string LastOf(FoldServer server) { lock (_gate) return _all.TryGetValue(server.Key, out var kept) ? kept.Last : ""; }

    public void Pick(FoldServer server, EntryPick pick) => Change(server.Key, old => (pick, true, old.Last));
    public void Worked(FoldServer server, string line) => Change(server.Key, old => old.Last == line ? old : (old.Pick, old.Said, line));

    void Change(string key, Func<(EntryPick Pick, bool Said, string Last), (EntryPick, bool, string)> change)
    {
        lock (_gate)
        {
            var old = _all.TryGetValue(key, out var kept) ? kept : (EntryPick.Automatic, false, ""); var now = change(old); if (now == old) return; _all[key] = now; if (file is null) return;
            var servers = new JsonObject(); foreach (var (k, v) in _all.OrderBy(x => x.Key, StringComparer.Ordinal)) { var o = new JsonObject(); if (v.Said) { o["entry"] = v.Pick.Entry; o["way"] = v.Pick.Way; if (v.Pick.Line.Length > 0) o["line"] = v.Pick.Line; } if (v.Last.Length > 0) o["last"] = v.Last; servers[k] = o; }
            try { var tmp = file + ".tmp"; File.WriteAllText(tmp, new JsonObject { ["v"] = 1, ["servers"] = servers }.ToJsonString()); File.Move(tmp, file, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // the pick lives on in memory; a full disk stops no connect
        }
    }

    static Dictionary<string, (EntryPick, bool, string)> Load(string? file)
    {
        var all = new Dictionary<string, (EntryPick, bool, string)>(); if (file is null || !File.Exists(file)) return all;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(file))?["servers"] is not JsonObject servers) return all; static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            foreach (var (key, node) in servers) if (node is JsonObject o) all[key] = (new EntryPick(S(o["entry"]), S(o["way"]), S(o["line"])), o.ContainsKey("entry"), S(o["last"]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }   // unreadable = nothing was picked: the chosen line counts
        return all;
    }
}
