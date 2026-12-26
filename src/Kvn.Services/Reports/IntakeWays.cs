namespace Kvn.Services.Reports;

/// One way to the intake: the road (`direct` or `tunnel`, what a record says about its own way) and the name; when it joins the race.
public sealed record IntakeWay(string Via, string Host); public sealed record IntakeStart(TimeSpan At, IntakeWay Way);

/// Which ways to the report intake are tried and when (owner 2026-12-25: «надо чтобы всё через впн проверялось, если напрямую оно не работает», «нужно ускорять, быстрее»). The ways overlap: a straight request, another name a little later, and the VPN joins after `OtherRoad`
/// without an answer; the first answer wins. One after another they took two minutes where the packets of our addresses are dropped in silence (126 s measured on Android 0.7.20). What is raced is only a small question; a report or a complaint is then sent once, by the
/// way that answered (through the VPN on the very connection that won: a new one costs seconds on a weak line). Straight first, because the intake then sees the person's own network; the road that answered begins the next race for half an hour, also after a restart (`file`). Same rules as Android `IntakeWays`.
public sealed class IntakeWays(string? file = null)
{
    public const long ProvenMs = 60_000, RememberMs = 30 * 60_000;
    public static readonly TimeSpan OtherRoad = TimeSpan.FromSeconds(1), NextName = TimeSpan.FromSeconds(0.7), OneRequest = TimeSpan.FromSeconds(8), Race = TimeSpan.FromSeconds(9), Token = TimeSpan.FromSeconds(3);
    readonly object _gate = new(); IntakeWay? _last; long _roadAt, _provenAt; bool _loaded = file is null;

    void Load()
    {
        if (_loaded) return; _loaded = true;
        try { if (File.Exists(file) && File.ReadAllLines(file!) is { Length: >= 3 } said && said[0] is ReportContract.SentDirect or ReportContract.SentTunnel && IngestHosts.IsHostName(said[1]) && long.TryParse(said[2], out var at)) { _last = new(said[0], said[1]); _roadAt = at; } } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    void Save() { if (file is null) return; try { Directory.CreateDirectory(Path.GetDirectoryName(file)!); if (_last is null) File.Delete(file); else File.WriteAllLines(file, new[] { _last.Via, _last.Host, _roadAt.ToString(System.Globalization.CultureInfo.InvariantCulture) }); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    /// The way that answered less than a minute ago: a send needs no race.
    public IntakeWay? Proven(bool tunnelUp, long now) { lock (_gate) return _last is { } way && now - _provenAt is >= 0 and < ProvenMs && (tunnelUp || way.Via == ReportContract.SentDirect) ? way : null; }

    public IReadOnlyList<IntakeStart> Starts(bool tunnelUp, long now, Func<string, IReadOnlyList<string>> hosts)
    {
        IntakeWay? known; lock (_gate) { Load(); known = _last is not null && now - _roadAt is >= 0 and < RememberMs ? _last : null; }
        var roads = !tunnelUp ? new[] { ReportContract.SentDirect } : known?.Via == ReportContract.SentTunnel ? new[] { ReportContract.SentTunnel, ReportContract.SentDirect } : new[] { ReportContract.SentDirect, ReportContract.SentTunnel };
        return roads.SelectMany((via, road) => hosts(via).OrderBy(h => known?.Via == via && known.Host == h ? 0 : 1).Take(IngestHosts.TriesPerPath).Select((h, i) => new IntakeStart(road * OtherRoad + i * NextName, new IntakeWay(via, h)))).OrderBy(s => s.At).ToList();
    }

    /// The half hour is counted from the moment this road was found, not from the last request: the straight one gets its turn again in time.
    public void Answered(IntakeWay way, long now) { lock (_gate) { Load(); var before = (_last, _roadAt); if (way.Via != _last?.Via || now - _roadAt is < 0 or >= RememberMs) _roadAt = now; _last = way; _provenAt = now; if (before != (_last, _roadAt)) Save(); } }
    /// The straight road was found closed less than half an hour ago.
    public bool StraightClosed(long now) { lock (_gate) { Load(); return _last?.Via == ReportContract.SentTunnel && now - _roadAt is >= 0 and < RememberMs; } }
    /// A way that was proven did not take the send: the next one races again.
    public void Failed(IntakeWay way) { lock (_gate) if (_last == way) _last = null; }
    /// Another network: what was found out about the ways is of no use.
    public void Forget() { lock (_gate) { _loaded = true; _last = null; } }

    /// Overlapping attempts; the first answer wins, the others are cancelled. An attempt that failed at once lets the next one begin at once. Null = nobody answered in time. `failed`: an attempt that ended without an answer before the race was over.
    public static async Task<T?> FirstAsync<T>(IReadOnlyList<TimeSpan> starts, TimeSpan deadline, Func<int, CancellationToken, Task<T?>> attempt, Action<int>? failed = null, CancellationToken ct = default) where T : class
    {
        using var over = CancellationTokenSource.CreateLinkedTokenSource(ct); var stop = over.Token; var clock = System.Diagnostics.Stopwatch.StartNew(); var running = new Dictionary<Task<T?>, int>(); int next = 0;
        // `stop` is taken beforehand: an attempt may get its thread only after the race is over, and a closed source gives its token to nobody.
        async Task<T?> One(int number) { if (stop.IsCancellationRequested) return null; using var one = CancellationTokenSource.CreateLinkedTokenSource(stop); one.CancelAfter(OneRequest); try { return await attempt(number, one.Token); } catch (Exception e) when (e is OperationCanceledException or IOException or HttpRequestException or InvalidOperationException) { return null; } }
        try
        {
            while (clock.Elapsed < deadline)
            {
                ct.ThrowIfCancellationRequested(); while (next < starts.Count && (running.Count == 0 || starts[next] <= clock.Elapsed)) { int number = next++; running[Task.Run(() => One(number))] = number; }
                if (running.Count == 0) return null;
                var left = deadline - clock.Elapsed; if (next < starts.Count && starts[next] - clock.Elapsed < left) left = starts[next] - clock.Elapsed; if (left < TimeSpan.FromMilliseconds(1)) left = TimeSpan.FromMilliseconds(1);
                if (await Task.WhenAny(running.Keys.Cast<Task>().Append(Task.Delay(left, ct))) is not Task<T?> done || !running.Remove(done, out var ended)) continue;
                if (await done is { } answer) return answer; failed?.Invoke(ended);
            }
            return null;
        }
        finally { over.Cancel(); }
    }
}
