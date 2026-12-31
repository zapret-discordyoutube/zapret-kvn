using System.Text.RegularExpressions;
namespace Kvn.Services;

/// The other names a subscription answers under (owner 2026-12-29: the addresses of subscriptions change when they are blocked, the person presses nothing). The header `fallback-domains` comes with an answer of the subscription itself, so only a
/// name the person already trusts can bring it; the whole list replaces the one before, without the header the stored one stays. The link of the person is asked first, a spare name when that one is silent for `HeadStart` or fails. The same rules as
/// Android `SpareNames`.
public static class SpareNames
{
    public const string Header = "fallback-domains"; public const int Max = 8; public static readonly TimeSpan HeadStart = TimeSpan.FromSeconds(3);
    static readonly Regex Name = new(@"^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{0,61}[a-z0-9]$", RegexOptions.Compiled);

    /// Bare names, the living ones first; null: no header, or nothing in it is a name. An address, a port or a path is no name.
    public static IReadOnlyList<string>? Parse(string? value)
    {
        var names = (value ?? "").Split(',').Select(n => n.Trim().ToLowerInvariant()).Where(n => n.Length <= 253 && Name.IsMatch(n)).Distinct().Take(Max).ToList(); return names.Count > 0 ? names : null;
    }

    /// The same link under every name but its own. A link without encryption has no spare ones.
    public static List<string> Links(string url, IEnumerable<string> names)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https") return new();
        return names.Where(n => !string.Equals(n, u.Host, StringComparison.OrdinalIgnoreCase)).Select(n => "https://" + (u.UserInfo.Length > 0 ? u.UserInfo + "@" : "") + n + u.AbsolutePath + u.Query).ToList();   // built as text, an encoded path keeps its %XX
    }

    public static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "";

    /// `Failed`: the names asked before that did not answer. One that was only slower is not among them (`RaceAsync`, `late`).
    public sealed record Won<T>(string Link, T Value, IReadOnlyDictionary<string, Exception> Failed);

    /// Asks the links in order: the next one starts when all before it have failed or `HeadStart` went by without an answer, and the first answer wins. `isAnswer`: this failure is the word of the service itself (the subscription has ended), no other name
    /// says anything else. When every name failed, the failure of the first one is thrown: it is the link the person knows. `late`: how a name ended that was still silent when another one won (null = it answered). It is asked to its own end, not cut:
    /// three seconds of silence are our haste and not a blocked name; until 1.0.37 such a name was reported with a timeout it never had.
    public static async Task<Won<T>> RaceAsync<T>(IReadOnlyList<string> links, Func<string, CancellationToken, Task<T>> ask, Func<Exception, bool> isAnswer, CancellationToken ct, TimeSpan? headStart = null, Action<string, string, Exception?>? late = null)
    {
        if (links.Count == 1) return new(links[0], await ask(links[0], ct), new Dictionary<string, Exception>());
        var all = CancellationTokenSource.CreateLinkedTokenSource(ct); bool won = false; var running = new List<(string Link, Task<T> Work)>(); var failed = new Dictionary<string, Exception>(); int started = 0;
        void StartNext() { var link = links[started++]; running.Add((link, Task.Run(() => ask(link, all.Token)))); }
        try
        {
            StartNext();
            while (true)
            {
                var waits = running.Select(r => (Task)r.Work).ToList(); if (started < links.Count) waits.Add(Task.Delay(headStart ?? HeadStart, all.Token));
                var done = await Task.WhenAny(waits); ct.ThrowIfCancellationRequested();
                var at = running.FindIndex(r => ReferenceEquals(r.Work, done)); if (at < 0) { StartNext(); continue; }
                var (name, work) = running[at]; running.RemoveAt(at);
                try { var value = await work; won = true; foreach (var (link, slow) in running) _ = slow.ContinueWith(t => { if (!t.IsCanceled) late?.Invoke(name, link, t.Exception?.GetBaseException()); }, TaskScheduler.Default); return new(name, value, failed); }
                catch (Exception e) when (!ct.IsCancellationRequested && !isAnswer(e)) { failed[name] = e; }
                if (failed.Count == links.Count) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed[links[0]]).Throw();
                if (running.Count == 0) StartNext();
            }
        }
        finally { if (!won) all.Cancel(); foreach (var (_, work) in running) _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); _ = Task.WhenAll(running.Select(r => r.Work)).ContinueWith(t => { _ = t.Exception; all.Dispose(); }, TaskScheduler.Default); }   // the task of WhenAll keeps the failures too: unread, .NET calls it a forgotten one
    }
}

/// A subscription did not answer under its own link, for the report about it: neither a link nor an address of the person. `Direct`: how the way past the VPN ended (`skipped`: there was none). `Spare`: helped | failed | none.
public sealed record FetchTrouble(bool Ours, string Host, int? Status, string Kind, string Route, string Direct, string Spare, string SpareHost = "");
