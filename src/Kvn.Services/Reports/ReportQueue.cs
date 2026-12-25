using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services.Reports;

/// JSON line per attempt, written whole; at most `capacity` records, a week at most (port of `ReportQueue`).
public sealed class ReportQueue(string path, int capacity = ReportQueue.DefaultCapacity)
{
    public const int DefaultCapacity = 500; readonly object _lock = new();

    /// A record with the report_id of one still waiting replaces it (an unsent first copy gives way to its completion: one record per attempt).
    public void Add(AttemptRecord record)
    {
        if (!ReportContract.IsValid(record)) return;
        lock (_lock) { var kept = Read().Where(old => !(record.ReportId.Length > 0 && old.ReportId == record.ReportId)).ToList(); kept.Add(record); Write(kept.Skip(Math.Max(0, kept.Count - capacity)).ToList()); }
    }

    public List<AttemptRecord> Pending(long nowMs)
    {
        lock (_lock) { var records = Read(); var fresh = records.Where(r => ReportContract.IsFresh(r, nowMs)).ToList(); if (fresh.Count != records.Count) Write(fresh); return fresh; }
    }

    public void Remove(IEnumerable<AttemptRecord> sent)
    {
        var list = sent.ToList(); if (list.Count == 0) return;
        lock (_lock) { var left = Read(); foreach (var r in list) { var line = ReportContract.QueueLine(r); var at = left.FindIndex(x => ReportContract.QueueLine(x) == line); if (at >= 0) left.RemoveAt(at); } Write(left); }
    }

    public int Size() { lock (_lock) return Read().Count; }

    List<AttemptRecord> Read()
    {
        string[] lines; try { lines = File.ReadAllLines(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
        return lines.Where(l => l.Trim().Length > 0).Select(ReportContract.ParseQueueLine).Where(r => r is not null).Select(r => r!).ToList();
    }

    void Write(List<AttemptRecord> records)
    {
        if (records.Count == 0) { try { File.Delete(path); } catch (IOException) { } return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); var tmp = path + ".tmp"; File.WriteAllText(tmp, string.Concat(records.Select(r => ReportContract.QueueLine(r) + "\n")), new UTF8Encoding(false)); File.Move(tmp, path, true);
    }
}

/// Ingest names (owner 2026-11-19): `reports.zapret.moe` is usually cut in Russia (the zone `zapret.moe` is filtered by SNI), so the ingest is also served under random names of the zapret-links pool (service `reports`: a bridge to the same
/// ingest, which still sees the sender's network). The names come from the shared zapret-links feed: `services.reports.hosts` of its entry pages. The app keeps only a fixed seed: pool names are never removed (zapret-links only stops handing
/// them out), so the names of the release day stay a working reserve. Same rules as Android `IngestHosts`.
public static class IngestHosts
{
    public const string Fixed = "reports.zapret.moe";
    public static readonly string[] Seed = { "oeifnxndqq.fuckingspeedtest.com", "wkjjjdcycb.osjcpjzipyb.click", Fixed };
    /// The zapret-links entry page: the only place of this address in the program, the page «О нас» takes it from here. Google gives a new deployment a new address and the old one then answers 404 (2026-11-22).
    public const string EntryPage = "https://script.google.com/macros/s/AKfycbxW1N9fe8QG4e0kemVM_uD9e3hnzNdx0fBSaVISyIsK_gG_O4FY1neDHAGUE3AHvDs4/exec";
    public static readonly string[] Feeds =
    {
        EntryPage + "?format=json",
        "https://gist.githubusercontent.com/fuckyourkn/ecb9b6a03f53bddcdd47023ebc12d4f9/raw/targets.json",
    };
    public const int MaxFeedBytes = 64 * 1024, MaxHosts = 8, TriesPerPath = 4;
    /// One request body. The TSPU freezes a TCP connection to part of the foreign networks after ~25 packets both ways (~16 KB), counted per connection: a TLS handshake with a certificate is ~6-8 packets, 8 KB of body ~6, the answer 1-2, so one
    /// request stays near 15 packets, and every batch goes on its own new connection.
    public const int MaxBodyBytes = 8 * 1024;
    public const long FailedForMs = 30 * 60 * 1000, FeedMaxAgeMs = 24L * 3600 * 1000, FeedRetryAfterMs = 3600 * 1000;
    static readonly Regex HostRe = new(@"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+$", RegexOptions.Compiled);

    public static string DomainOf(string host) { var i = host.IndexOf('.'); return i >= 0 ? host[(i + 1)..] : host; }
    public static bool IsHostName(string host) { var m = HostRe.Match(host); return host.Length <= 253 && m.Success && m.Length == host.Length; }

    /// `services.reports.hosts` of an entry page or links.json; a name only under `domains` of the same document (without it, under a seed domain), at most `MaxHosts`. A broken document gives nothing.
    public static List<string> ParseFeed(string text)
    {
        JsonNode? document; try { document = JsonNode.Parse(text); } catch (JsonException) { return new(); }
        if (document is not JsonObject o) return new();
        var domains = o["domains"] is JsonArray d ? d.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s.ToLowerInvariant() : null).Where(s => s is not null).Select(s => s!).ToList() : new List<string>();
        if (domains.Count == 0) domains = Seed.Select(DomainOf).ToList();
        if (o["services"] is not JsonObject services || services["reports"] is not JsonObject reports || reports["hosts"] is not JsonArray hosts) return new();
        var result = new List<string>();
        foreach (var item in hosts)
        {
            if (item is not JsonValue v || !v.TryGetValue<string>(out var raw)) continue; var host = raw.Trim().ToLowerInvariant();
            if (IsHostName(host) && domains.Any(x => host.EndsWith("." + x, StringComparison.Ordinal)) && !result.Contains(host)) result.Add(host);
            if (result.Count >= MaxHosts) break;
        }
        return result;
    }

    /// The names for one send: the feed's and the seed, shuffled, alternating domains; `failed` (recently silent) at the end, the cut `Fixed` last of the working ones. `shuffle` is the in-place shuffle of a `random.Random`-like source.
    public static List<string> Order(IEnumerable<string> learned, ISet<string> failed, Action<List<string>> shuffle)
    {
        var every = learned.Concat(Seed).Distinct().ToList(); var fresh = every.Where(h => !failed.Contains(h)).ToList(); var pool = fresh.Where(h => h != Fixed).ToList(); shuffle(pool);
        var groups = new List<List<string>>(); var index = new Dictionary<string, int>();
        foreach (var host in pool) { var d = DomainOf(host); if (!index.TryGetValue(d, out var at)) { at = groups.Count; index[d] = at; groups.Add(new()); } groups[at].Add(host); }
        var interleaved = new List<string>();
        while (groups.Any(g => g.Count > 0)) foreach (var g in groups) if (g.Count > 0) { interleaved.Add(g[0]); g.RemoveAt(0); }
        return interleaved.Concat(fresh.Where(h => h == Fixed)).Concat(every.Where(failed.Contains)).ToList();
    }
}

/// The ingest names learnt from the feed and when. The feed is asked on an event (a send), never by a timer: when the names are older than a day or none answered, at most once an hour.
public sealed class IngestHostCache(string path)
{
    readonly object _lock = new(); bool _loaded; List<string> _hosts = new(); long _fetchedAtMs; long? _lastAttemptMs;
    public List<string> Hosts() { lock (_lock) { Load(); return _hosts.ToList(); } }

    public bool FeedDue(long nowMs, bool nothingAnswered)
    {
        lock (_lock) { Load(); if (_lastAttemptMs is not null && nowMs - _lastAttemptMs >= 0 && nowMs - _lastAttemptMs < IngestHosts.FeedRetryAfterMs) return false; return nothingAnswered || _hosts.Count == 0 || !(nowMs - _fetchedAtMs >= 0 && nowMs - _fetchedAtMs < IngestHosts.FeedMaxAgeMs); }
    }

    public void NoteFeedAttempt(long nowMs) { lock (_lock) _lastAttemptMs = nowMs; }

    public void Store(IReadOnlyList<string> learned, long nowMs)
    {
        if (learned.Count == 0) return;
        lock (_lock) { Load(); _hosts = learned.Take(IngestHosts.MaxHosts).ToList(); _fetchedAtMs = nowMs; Directory.CreateDirectory(Path.GetDirectoryName(path)!); var tmp = path + ".tmp"; File.WriteAllText(tmp, string.Join("\n", new[] { nowMs.ToString(CultureInfo.InvariantCulture) }.Concat(_hosts)) + "\n", new UTF8Encoding(false)); File.Move(tmp, path, true); }
    }

    void Load()
    {
        if (_loaded) return; _loaded = true;
        try
        {
            var lines = File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0).ToList(); _fetchedAtMs = long.Parse(lines[0], CultureInfo.InvariantCulture);
            _hosts = lines.Skip(1).Select(h => h.ToLowerInvariant()).Where(IngestHosts.IsHostName).Distinct().Take(IngestHosts.MaxHosts).ToList();   // the domains were checked against the feed's `domains` when stored; here only the shape
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentOutOfRangeException or UnauthorizedAccessException) { _hosts = new(); _fetchedAtMs = 0; }
    }
}
