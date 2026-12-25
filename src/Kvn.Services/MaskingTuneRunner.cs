using Kvn.Masking;
using static Kvn.Masking.Tester;
namespace Kvn.Services;

public abstract record TuneState;
public sealed record TuneIdle : TuneState;
public sealed record TuneRunning(string ServerName, int Candidate, int Candidates, string Title) : TuneState;
public sealed record TuneDone(string ServerName, string NodeId, IReadOnlyList<Ranked> Ranked, string? Kept = null) : TuneState;
public sealed record TuneFailed(string Message) : TuneState;

/// What the runner needs from the app: the connected server, a reconnect, the user's own stop. Kept as an interface so the run is tested without a window.
public interface ITuneHost
{
    /// The server the tunnel is connected to, or null.
    StoredServer? Connected { get; }
    /// The local HTTP port of a proxy-mode session; null in TUN mode (a plain request already goes through the tunnel).
    int? HttpPort { get; }
    /// Restart the connection on the same server; true when it is up again.
    Task<bool> ReconnectAsync(CancellationToken ct);
    /// The user switched the VPN off during the run: it is never switched back on.
    bool UserStopped { get; }
    /// Store the candidate as the server's own choice.
    void Keep(string nodeId, MaskingOverride value);
}

/// «Подобрать» маскировки: the runner over the pure `Tester` (port of `application/masking_tune_service.py`, same as Android `MaskingTuner`). For each candidate it sets the in-memory trial for the selected server,
/// reconnects, waits until the session is up, runs the planned transfers through the tunnel and hands the numbers back; the tester decides the order, the pauses and the verdicts. At the end the trial is dropped and the
/// session is rebuilt with the saved settings. Nothing is stored until the user keeps a result. Started only by the user and only while connected; one run at a time.
public sealed class MaskingTuneRunner(MaskingRuntime masking, ITuneHost host, Func<int?, CancellationToken, Task<(Transfer Transfer, int? FirstByteMs)>>? transfer = null, Func<int, CancellationToken, Task>? pause = null, Random? rng = null)
{
    readonly Func<int?, CancellationToken, Task<(Transfer, int?)>> _transfer = transfer is null ? (port, ct) => MaskingTransfer.RunAsync(port, MaskingTransfer.DefaultUrl, ct) : async (p, ct) => await transfer(p, ct);
    readonly Func<int, CancellationToken, Task> _pause = pause ?? ((ms, ct) => Task.Delay(ms, ct));
    CancellationTokenSource? _cts;
    public TuneState State { get; private set; } = new TuneIdle();
    public event Action<TuneState>? StateChanged;
    public bool Running => _cts is not null;
    void Set(TuneState s) { State = s; StateChanged?.Invoke(s); }

    public void Cancel() => _cts?.Cancel();
    public void Dismiss() { if (!Running) Set(new TuneIdle()); }

    public void Keep(Candidate candidate)
    {
        if (State is not TuneDone done) return;
        host.Keep(done.NodeId, candidate.Override); Set(done with { Kept = candidate.Id });
    }

    /// The whole run. Returns when it is done, failed or cancelled; the state tells which.
    public async Task RunAsync(CancellationToken outer = default)
    {
        if (Running) return;
        if (host.Connected is not { } server) { Set(new TuneFailed("Подключите VPN: подбор идёт через выбранный сервер.")); return; }
        var node = Kvn.Runtime.PlanNode.From(server.ToImported(), server.Id); var shape = node.Outbound.Count > 0 ? Apply.ShapeOf(node.Outbound) : null;
        if (shape is null) { Set(new TuneFailed("Для этого сервера подбирать нечего.")); return; }
        var stored = masking.Stored; var chosen = Candidates(shape, Merge.Of(stored, server.Id, shape).Masking);
        if (chosen.Count == 0) { Set(new TuneFailed("Для этого сервера подбирать нечего: у Hysteria2 маскировка задаётся в самой ссылке.")); return; }
        var steps = Plan(chosen, rng);
        _cts = CancellationTokenSource.CreateLinkedTokenSource(outer); var ct = _cts.Token;
        var measurements = new List<Measurement>(); TuneState? final = null; bool restore = true;
        try
        {
            for (int i = 0; i < chosen.Count; i++)
            {
                if (host.UserStopped) { final = new TuneFailed("VPN выключен: подбор остановлен."); restore = false; break; }
                var candidate = chosen[i]; Set(new TuneRunning(ServerNaming.WithoutFlag(server.Name), i + 1, chosen.Count, candidate.Title));
                masking.BeginTrial(server.Id, candidate.Override, candidate.Title);
                bool ok = await host.ReconnectAsync(ct);
                if (host.UserStopped) { final = new TuneFailed("VPN выключен: подбор остановлен."); restore = false; break; }
                if (!ok) { measurements.Add(new Measurement(candidate, Array.Empty<Transfer>(), null, false)); continue; }
                if (host.Connected?.Id != server.Id) { final = new TuneFailed($"Во время подбора VPN перешёл на другой сервер: результаты были бы не про «{ServerNaming.WithoutFlag(server.Name)}»."); break; }
                var transfers = new List<Transfer>(); var firstBytes = new List<int>();
                foreach (var step in steps.Where(s => s.Candidate == candidate))
                {
                    await _pause(step.PauseBeforeMs, ct);
                    var (t, first) = await _transfer(host.HttpPort, ct); transfers.Add(t); if (first is { } f) firstBytes.Add(f);
                }
                measurements.Add(new Measurement(candidate, transfers, firstBytes.Count > 0 ? firstBytes.Min() : null));
            }
            final ??= new TuneDone(ServerNaming.WithoutFlag(server.Name), server.Id, JudgeRun(measurements));
        }
        catch (OperationCanceledException) { final = new TuneIdle(); }
        finally
        {
            masking.EndTrial(); _cts?.Dispose(); _cts = null;
            if (restore && !host.UserStopped) { try { await host.ReconnectAsync(CancellationToken.None); } catch (Exception e) when (e is IOException or InvalidOperationException or Kvn.Cores.SessionException) { } }   // the session returns to the saved settings
        }
        Set(final!);
    }
}
