namespace Kvn.Cores;

/// The start check of a helper core (NaiveProxy, Hysteria2): the first real answer of the internet through the server means «connected». The requests OVERLAP. One after another, a single silent site held a line that already
/// carried the programs: on the owner's PC (2026-12-23) www.google.com took the stream and said nothing for 10.3 s, and only then connectivitycheck.gstatic.com was asked and answered in 1.0 s.
/// Pure of any core: the caller gives the request, the clock of the wait and what an accepted stream does to it.
public static class StartProbes
{
    /// The next site is asked when the ones before it have said nothing for this long; a healthy line answers the first request well inside it, so it still sees one request.
    public static readonly TimeSpan Overlap = TimeSpan.FromMilliseconds(1500);
    /// After a request that failed (a refusal comes back at once) the next one waits this long.
    public static readonly TimeSpan AfterFailure = TimeSpan.FromSeconds(1);

    public enum End { Answered, CoreExited, OtherFamily, Silent }
    /// `Host`, `Number` and `Ms`: the request that answered, which one it was and how long after the first one began.
    public sealed record Outcome(End End, string Host, int Number, long Ms, IReadOnlyDictionary<string, string> Errors);

    /// `accepted`: the server took a stream for the first time (its delay in ms); returns the new end of the wait. `familyWindow`: a server that took nothing over this address family by then is left for the other one.
    /// `failed`: one line for the journal per request that did not answer.
    public static async Task<Outcome> RunAsync(IReadOnlyList<(string Host, string Path)> sites, Func<string, string, CancellationToken, Task<Socks5Probe.Staged>> request, TimeSpan wait, Task coreExited,
        Func<TimeSpan, long, TimeSpan>? accepted = null, TimeSpan? familyWindow = null, Action<string>? failed = null, TimeSpan? overlap = null, TimeSpan? afterFailure = null, CancellationToken ct = default)
    {
        TimeSpan between = overlap ?? Overlap, pause = afterFailure ?? AfterFailure; var clock = System.Diagnostics.Stopwatch.StartNew(); TimeSpan deadline = wait, next = TimeSpan.Zero; int number = 0; bool taken = false;
        var errors = new Dictionary<string, string>(); var running = new List<(string Host, int Number, TimeSpan At, Task<Socks5Probe.Staged> Answer)>(); using var all = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested(); if (coreExited.IsCompleted) return new(End.CoreExited, "", 0, clock.ElapsedMilliseconds, errors);
                foreach (var done in running.Where(r => r.Answer.IsCompleted).ToList())
                {
                    running.Remove(done); var staged = await done.Answer; if (staged.Accepted && !taken) { taken = true; deadline = accepted?.Invoke(deadline, staged.AcceptedMs) ?? deadline; }
                    if (staged.Error is null) return new(End.Answered, done.Host, done.Number, clock.ElapsedMilliseconds, errors);
                    errors[done.Host] = staged.Error; failed?.Invoke($"запрос {done.Number} ({done.Host}) не ответил за {(clock.Elapsed - done.At).TotalSeconds:0.0} с: {staged.Error}");
                    // The next request would start after the pause: this family is given up when that is past its window (not when its server took a stream: it is alive, only slow).
                    if (familyWindow is { } window && !taken && clock.Elapsed + pause >= window) return new(End.OtherFamily, "", 0, clock.ElapsedMilliseconds, errors);
                    if (clock.Elapsed + pause < next) next = clock.Elapsed + pause;
                    if (running.Count == 0 && next < clock.Elapsed + pause) next = clock.Elapsed + pause;
                }
                var now = clock.Elapsed;
                if (now < deadline && now >= next && running.Count < sites.Count) { var (host, path) = sites[number++ % sites.Count]; running.Add((host, number, now, request(host, path, all.Token))); next = now + between; continue; }
                if (now >= deadline && running.Count == 0) return new(End.Silent, "", 0, clock.ElapsedMilliseconds, errors);
                var events = new List<Task>(running.Select(r => (Task)r.Answer)) { coreExited };
                if (now < deadline && running.Count < sites.Count) events.Add(Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, Math.Min((next - now).TotalMilliseconds, (deadline - now).TotalMilliseconds))), all.Token));
                await Task.WhenAny(events);
            }
        }
        finally { all.Cancel(); foreach (var r in running) _ = r.Answer.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); }   // the ones still asking are closed, their end is nobody's news
    }
}
