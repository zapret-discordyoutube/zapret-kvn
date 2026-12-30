using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kvn.Cores;
using Kvn.Outage;
using Kvn.Services.Reports;
namespace Kvn.Services.Servers;

/// The red marks of the lines that do not connect from this PC (the rules are `Kvn.Outage.LineMarks`): which attempts count, which network the PC is in, and the file they are kept in between runs. The file holds hashes only, never a name or an address.
/// Everything runs one after another on a background thread: the network is read from the adapters, 270-430 ms on a PC with many of them, and must never be read on the window thread.
public sealed class LineMarkStore : IDisposable
{
    sealed record FileForm(string Network, List<LineMarks.Saved> Lines);
    readonly LineMarks _marks = new(); readonly string? _path; readonly Func<string> _network; readonly Func<DateTime> _now; readonly object _gate = new(); Task _tail = Task.CompletedTask; readonly bool _listens;

    /// `true` when the PC came into another network and what was known about the lines is forgotten. Raised on a background thread.
    public event Action<bool>? Changed;

    public LineMarkStore(string? path, Func<string>? network = null, Func<DateTime>? now = null, bool listen = true)
    {
        _path = path; _network = network ?? (() => NetworkFingerprint.Current("")); _now = now ?? (() => DateTime.UtcNow);
        try { if (path is not null && File.Exists(path) && JsonSerializer.Deserialize<FileForm>(File.ReadAllText(path)) is { Network: not null, Lines: not null } f) _marks.Load(f.Network, f.Lines); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        _listens = listen && path is not null;
    }
    /// Reads the network now and follows its changes (after the owner has subscribed to `Changed`: the PC may have moved while the app was closed).
    public void Start() { if (!_listens) return; NetworkChange.NetworkAddressChanged += OnAddressChanged; Run(() => false); }

    /// The line by what it is, not by its id: a refresh of the subscription may give the servers new ids and another order.
    public static string Key(StoredServer s) => Hash($"{s.Scheme.ToLowerInvariant()}|{s.Server.ToLowerInvariant()}|{s.Port}|{(s.ProviderName.Length > 0 ? s.ProviderName : s.Name)}");
    static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 8);

    /// What a finished attempt says about the line; null = nothing (the person cancelled, the app or the PC failed, not the line, or the connect finished: Xray dials the server only with the first request, so that proves nothing yet).
    public static LineSign? SignOf(ConnectAttempt a) => a.Succeeded || a.Cancelled || a.ErrorMessage is null ? null : a.ErrorKind == "ProbeFailed" || RuntimeErrors.Classify(a.ErrorMessage).Code.StartsWith("TARGET_", StringComparison.Ordinal) ? LineSign.ConnectFailed : null;

    /// Listens to the connection of the app: failed starts, answers through the tunnel, a server that went silent; and keeps the automatic choice away from the marked lines.
    public void Follow(ConnectionService conn, ConnectionSupervisor sup)
    {
        conn.Attempt += a => Note(a); sup.LineAnswered += s => Note(s, LineSign.Worked); sup.MarkedLines = servers => Marked(servers).Keys.ToHashSet();
        sup.SilenceChanged += s =>
        {
            if (s is null or { Local: true }) return; if (s.Check == ServerCheck.NoHandshake) InternetWorks();   // its address answered: the way out of this PC works
            Note(s.Server, s.Down < FirmSilence ? LineSign.NoAnswer : LineSign.ConnectFailed);   // a fresh line is left after 5 s: enough to try another one, too little for a verdict
        };
    }
    static readonly TimeSpan FirmSilence = TimeSpan.FromSeconds(10);
    public Task Note(ConnectAttempt a) => SignOf(a) is { } sign ? Note(a.Server, sign) : Task.CompletedTask;
    public Task Note(StoredServer s, LineSign sign) => Run(() => _marks.Note(Key(s), sign, _now()));
    /// Something past the lines proved that the internet of this PC works.
    public Task InternetWorks() => Run(() => _marks.NetworkWorks(_now()));

    /// When the last failure of a marked line was; null = the line is not marked.
    public DateTime? Since(StoredServer s) { lock (_gate) return _marks.MarkedSince(Key(s), _now()); }
    /// The marked lines of a list (one pass: the key of every line is a hash).
    public IReadOnlyDictionary<string, DateTime> Marked(IEnumerable<StoredServer> servers)
    {
        lock (_gate) { var found = new Dictionary<string, DateTime>(); var now = _now(); if (_marks.Empty) return found; foreach (var s in servers) if (_marks.MarkedSince(Key(s), now) is { } at) found[s.Id] = at; return found; }
    }

    void OnAddressChanged(object? sender, EventArgs e) => Run(() => false);

    Task Run(Func<bool> act)
    {
        lock (_gate) return _tail = _tail.ContinueWith(_ =>
        {
            bool forgot, changed; string network; try { network = _network(); } catch (Exception) { network = ""; }
            if (network.Length > 0) network = Hash(network);
            lock (_gate) { forgot = _marks.OnNetwork(network); changed = act(); if (changed || forgot) Save(); }
            if (changed || forgot) Changed?.Invoke(forgot);
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }
    void Save()
    {
        if (_path is null) return;
        try { var tmp = _path + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(new FileForm(_marks.Network, _marks.Save(_now()).ToList()))); File.Move(tmp, _path, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    public void Dispose() { if (_listens) NetworkChange.NetworkAddressChanged -= OnAddressChanged; }
}
