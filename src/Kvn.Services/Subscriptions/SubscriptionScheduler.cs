namespace Kvn.Services;

/// What the scheduler reads from the user's settings (the global switches sit above each subscription's own).
public sealed record SubscriptionSchedule(bool AutoUpdate = true, bool CheckOnStartup = true, int CheckIntervalMinutes = 30, bool AutoReconnect = true)
{
    public const int MinMinutes = 5, MaxMinutes = 1440;
    public TimeSpan Interval => TimeSpan.FromMinutes(Math.Clamp(CheckIntervalMinutes, MinMinutes, MaxMinutes));
}

/// Runs the refreshes that are due (auto-update, the pause after a failure, the retry through the VPN) one at a time, in the background, never on the UI thread.
/// Port of `_check_due_subscriptions` / `_retry_subscriptions_via_tunnel` of the Python controller.
public sealed class SubscriptionScheduler(Library library, Func<int> tunnelProxyPort, Func<SubscriptionSchedule> schedule) : IDisposable
{
    readonly SemaphoreSlim _one = new(1, 1); CancellationTokenSource? _cts; Task? _loop;
    /// A refresh finished (ok or not): (subscription name, outcome or null, failure text).
    public event Action<string, UpdateOutcome?, string?>? Finished;
    /// A refresh changed or removed the selected server and the user allows automatic reconnects: restart the connection.
    public event Action? ReconnectNeeded;
    public Func<bool> Connected { get; set; } = () => false;

    /// Starts the background loop: one check at startup (when enabled), then one per interval.
    public void Start()
    {
        if (_loop is not null) return; _cts = new CancellationTokenSource(); var token = _cts.Token;
        _loop = Task.Run(async () =>
        {
            try
            {
                if (schedule().AutoUpdate && schedule().CheckOnStartup) await CheckDueAsync(token, opening: true);
                while (!token.IsCancellationRequested) { await Task.Delay(schedule().Interval, token); await CheckDueAsync(token); }
            }
            catch (OperationCanceledException) { }
        });
    }

    /// `opening`: the app was started, its window opened or a connection made, so our own service's list is refetched once it is older than an hour (`Library.IsDueOnOpen`).
    public async Task CheckDueAsync(CancellationToken ct = default, bool opening = false)
    {
        if (!schedule().AutoUpdate) return;
        Func<StoredSubscription, bool> due = opening ? s => Library.IsDueOnOpen(s, DateTime.UtcNow) : s => Library.IsDue(s, DateTime.UtcNow);
        List<string> ids; lock (library.State) ids = library.State.Subscriptions.Where(due).Select(s => s.Id).ToList();
        foreach (var id in ids) await RefreshAsync(id, ct, due);
    }

    /// The first frames of an opened window come first: a changed list rebuilds the server table on the window thread.
    public static TimeSpan OpenDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// The window was opened or a connection made: refetch what is due, our own service's list included once it is an hour old. Never throws, never blocks the caller.
    public void CheckOnOpen() { if (_loop is null) return; var token = _cts?.Token ?? default; _ = Task.Run(async () => { try { await Task.Delay(OpenDelay, token); await CheckDueAsync(token, opening: true); } catch (OperationCanceledException) { } catch (ObjectDisposedException) { } }); }   // only once Start ran: a picture-taking or test run fetches nothing

    /// Subscriptions that could not be loaded while the VPN was off load now, through it, without waiting for the pause.
    public async Task RetryViaTunnelAsync(CancellationToken ct = default)
    {
        if (!schedule().AutoUpdate || tunnelProxyPort() <= 0) return;
        List<string> ids; lock (library.State) ids = library.State.Subscriptions.Where(s => s.RetryViaTunnel).Select(s => s.Id).ToList();
        foreach (var id in ids) await RefreshAsync(id, ct);
    }

    /// `stillDue`: checked again once this refresh has its turn, so two checks that listed the same subscription (start and window opened at once) fetch it once.
    public async Task RefreshAsync(string id, CancellationToken ct = default, Func<StoredSubscription, bool>? stillDue = null)
    {
        await _one.WaitAsync(ct);
        try
        {
            StoredSubscription? sub; lock (library.State) sub = library.State.Subscriptions.FirstOrDefault(s => s.Id == id);
            var name = sub?.Name; if (sub is null || name is null) return;
            if (stillDue is not null) { bool due; lock (library.State) due = stillDue(sub); if (!due) return; }
            try
            {
                var outcome = await library.UpdateSubscriptionAsync(id, tunnelProxyPort(), ct: ct); Finished?.Invoke(name, outcome, null);
                // A refresh that changed or removed the SELECTED server needs a restart to take effect, but a restart drops every live connection:
                // with the switch "automatic reconnect" off it never happens by itself, the new data applies at the next connection the user makes.
                if (outcome.ReconnectRequired && Connected() && schedule().AutoReconnect) ReconnectNeeded?.Invoke();
            }
            catch (SubscriptionFetchException e) { Finished?.Invoke(name, null, e.Message); }
        }
        finally { _one.Release(); }
    }

    public void Dispose() { _cts?.Cancel(); }
}
