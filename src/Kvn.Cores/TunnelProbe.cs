namespace Kvn.Cores;

/// The check of a running session: a small request through the tunnel. Two sites of two providers (vpnbot 2026-12-23): with cp.cloudflare.com alone an exit that only fails to open Cloudflare looked like a dead server, was left and was
/// reported. The second site is asked when the first has failed or has said nothing for `Overlap`; the first answer wins, so a healthy line still sees one request. The site that answered last is asked first the next time.
public sealed class TunnelProbe
{
    public static readonly IReadOnlyList<string> Sites = new[] { "http://cp.cloudflare.com/generate_204", "http://connectivitycheck.gstatic.com/generate_204" };
    /// Inside the shortest limit of a check (2 to 5 s on a fresh line), so the second site has time to answer.
    public static readonly TimeSpan Overlap = TimeSpan.FromMilliseconds(1500);
    static readonly TimeSpan NoteEvery = TimeSpan.FromMinutes(10);
    readonly Action<string>? _note; string _first = ""; DateTime _noted = DateTime.MinValue;

    /// `note`: a journal line when another site had to answer.
    public TunnelProbe(Action<string>? note = null) => _note = note;

    static string Name(string site) => new Uri(site).Host;

    /// `status`: one request, its HTTP status. Returns the time of the request that answered. None answered within `limit`: `SessionException` that names every site and what it did.
    public async Task<TimeSpan> AskAsync(IReadOnlyList<string> sites, TimeSpan limit, Func<string, CancellationToken, Task<int>> status, TimeSpan? overlap = null, CancellationToken ct = default)
    {
        var between = overlap ?? Overlap; if (between > limit / 2) between = limit / 2;
        var order = sites.OrderBy(s => s == _first ? 0 : 1).ToList(); var said = order.ToDictionary(s => s, _ => "нет ответа"); int next = 0;
        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct); all.CancelAfter(limit); var running = new List<(string Site, System.Diagnostics.Stopwatch Clock, Task<int> Reply)>();
        try
        {
            while (true)
            {
                if (next < order.Count) { var site = order[next++]; running.Add((site, System.Diagnostics.Stopwatch.StartNew(), status(site, all.Token))); }
                var turn = next < order.Count ? Task.Delay(between, all.Token) : Task.Delay(Timeout.Infinite, all.Token); bool ask = false;
                while (!ask)
                {
                    await Task.WhenAny(running.Select(r => (Task)r.Reply).Append(turn));
                    foreach (var r in running.Where(r => r.Reply.IsCompleted).ToList())
                    {
                        running.Remove(r);
                        try { int code = await r.Reply; if (code < 400) { Answered(r.Site, order[0], said[order[0]]); return r.Clock.Elapsed; } said[r.Site] = $"HTTP {code}"; }
                        catch (Exception) when (ct.IsCancellationRequested) { ct.ThrowIfCancellationRequested(); }
                        catch (OperationCanceledException) { }   // the limit: it stays «нет ответа»
                        catch (Exception e) { said[r.Site] = e.GetBaseException().Message; }
                        ask = true;   // it failed: the next site at once
                    }
                    ct.ThrowIfCancellationRequested(); if (turn.IsCompleted) ask = true;
                    if (all.IsCancellationRequested || (running.Count == 0 && next >= order.Count)) throw new SessionException("ProbeFailed", $"запрос через туннель не получил ответа ({string.Join("; ", order.Take(next).Select(s => $"{Name(s)}: {said[s]}"))})", Array.Empty<string>());
                }
            }
        }
        finally { all.Cancel(); foreach (var r in running) _ = r.Reply.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); }
    }

    void Answered(string site, string first, string firstSaid)
    {
        _first = site; if (site == first || DateTime.UtcNow - _noted < NoteEvery) return; _noted = DateTime.UtcNow;
        _note?.Invoke($"{Name(first)}: {firstSaid}, но {Name(site)} ответил: сервер работает");
    }
}
