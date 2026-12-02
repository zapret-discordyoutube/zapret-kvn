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
                if (schedule().AutoUpdate && schedule().CheckOnStartup) await CheckDueAsync(token);
                while (!token.IsCancellationRequested) { await Task.Delay(schedule().Interval, token); await CheckDueAsync(token); }
            }
            catch (OperationCanceledException) { }
        });
    }

    public async Task CheckDueAsync(CancellationToken ct = default)
    {
        if (!schedule().AutoUpdate) return;
        List<string> due; lock (library.State) due = library.State.Subscriptions.Where(s => Library.IsDue(s, DateTime.UtcNow)).Select(s => s.Id).ToList();
        foreach (var id in due) await RefreshAsync(id, ct);
    }

    /// Subscriptions that could not be loaded while the VPN was off load now, through it, without waiting for the pause.
    public async Task RetryViaTunnelAsync(CancellationToken ct = default)
    {
        if (!schedule().AutoUpdate || tunnelProxyPort() <= 0) return;
        List<string> ids; lock (library.State) ids = library.State.Subscriptions.Where(s => s.RetryViaTunnel).Select(s => s.Id).ToList();
        foreach (var id in ids) await RefreshAsync(id, ct);
    }

    public async Task RefreshAsync(string id, CancellationToken ct = default)
    {
        await _one.WaitAsync(ct);
        try
        {
            var name = library.State.Subscriptions.FirstOrDefault(s => s.Id == id)?.Name; if (name is null) return;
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
