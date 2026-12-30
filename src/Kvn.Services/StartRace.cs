namespace Kvn.Services;

/// The chosen line of a start against the lines that could replace it (model: Android `StartRace`, 0.7.41). Until 1.0.34 the first NaiveProxy, Hysteria or AmneziaWG line was dropped after 5-8 s of silence whenever another one
/// existed. On Android the same limit was 29 % of all failed starts (95 127 starts in the week to 2026-12-29) while one good start in ten takes longer. Silence alone does not say whose fault it is; another line that answers does.
/// So after the head start a spare line is asked beside it, and the chosen one is left only when the spare has answered and it still has not. Nobody answers: it is the network, and the line keeps its whole time.
public static class StartRace
{
    /// `By` is null when the chosen line ended by itself (its own exception goes through); otherwise the line that answered first.
    public sealed record Outcome<T>(T? By) where T : class;

    /// `headStart` ends when the spare lines may be asked. `selected` gets a token that is cancelled only when a spare line has won. `accepted`: its server has taken a stream, so it is slow and not silent. `spare`: the first spare line that answers, null = none did.
    public static async Task<Outcome<T>> RunAsync<T>(Func<CancellationToken, Task> headStart, Func<CancellationToken, Task> selected, Func<bool> accepted, Func<CancellationToken, Task<T?>> spare, CancellationToken ct = default) where T : class
    {
        using var own = CancellationTokenSource.CreateLinkedTokenSource(ct); using var other = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var line = selected(own.Token);
        if (await Task.WhenAny(line, headStart(other.Token)) == line) { other.Cancel(); await line; return new(null); }
        var asked = AskAsync(spare, other.Token);
        if (await Task.WhenAny(line, asked) == line || accepted() || await asked is not { } winner) { await FinishAsync(line, other); return new(null); }
        // The spare has answered; the line may have ended or begun to answer in the same moment.
        if (line.IsCompleted || accepted()) { await FinishAsync(line, other); return new(null); }
        own.Cancel();
        try { await line; } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(winner); }
        return new(null);   // it connected although it was told to stop: then it stays
    }

    static async Task FinishAsync(Task line, CancellationTokenSource other) { try { await line; } finally { other.Cancel(); } }

    /// A check that cannot be made proves nothing against the chosen line.
    static async Task<T?> AskAsync<T>(Func<CancellationToken, Task<T?>> spare, CancellationToken ct) where T : class
    {
        try { return await spare(ct); } catch (Exception) { return null; }
    }
}

/// What the supervisor sees of a start it races: when the server was first asked, whether it took a stream, and whether the start was stopped because a spare line had answered.
public sealed class StartWatch(CancellationToken person)
{
    readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously); volatile Kvn.Cores.ConnectionSession? _session; CancellationToken _own;
    internal void Follow(Kvn.Cores.ConnectionSession session, CancellationToken own) { _own = own; _session = session; session.ServerAsked = () => _asked.TrySetResult(); }
    public Task Asked => _asked.Task;
    public bool Accepted => _session?.Accepted == true;
    /// The person did not stop it and nobody ended the connection: the race did.
    public bool Overtaken => _own.IsCancellationRequested && !person.IsCancellationRequested;
}

/// The chosen line said nothing and another one answered meanwhile: the start goes on with exactly that line.
public sealed class OvertakenException(StoredServer by) : Exception("сервер молчит, другой уже ответил") { public StoredServer By { get; } = by; }
