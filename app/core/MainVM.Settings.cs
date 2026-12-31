using Kvn.Cores;
using Kvn.Services;
namespace Kvn.Core;

/// A changed setting needs a new start of the connection, and a start cuts what goes through it. Owner 2026-12-31: «Да, нужно показывать, если есть какие-то звонки или ещё что-то, что это их нарушит». Nothing goes through = applied at once and in silence; otherwise
/// the person chooses between now and a quiet minute. Several settings are one question and one start. The same rules as Android `SettingRestart`.
public sealed partial class MainVM
{
    public const string ApplyTitle = "Применить настройку?", ApplyNow = "Применить сейчас", ApplyLater = "Когда станет тихо", ApplyWaiting = "Новая настройка включится, когда через VPN минуту ничего не будет передаваться.";
    public static string ApplyText(int talks) => (talks > 0 ? "Похоже, у вас идёт звонок. " : "") + "Сейчас через VPN идут данные. Если применить настройку сразу, звонок, игра или загрузка прервётся.";
    bool _applyAsking, _applyWaiting;
    /// A setting waits for a quiet minute: the panel says so and has a button.
    public bool ApplyWaits { get => _applyWaiting; private set { if (_applyWaiting == value) return; _applyWaiting = value; Raise(nameof(ApplyWaits)); } }
    public string ApplyWaitingText => ApplyWaiting; public string ApplyNowText => ApplyNow;
    public Cmd ApplyNowCmd => new(() => { ApplyWaits = false; _ = ReconnectToSelected(); });

    /// `what`: the setting in words, «Маскировка изменена»; empty = the caller has said it.
    async Task ApplyByRestartAsync(string what)
    {
        if (_conn.State != LinkState.On || _applyAsking || ApplyWaits) return;   // the open question or the wait covers this setting too
        if (!_sup.Busy || Dialogs is not { } dialogs) { if (what.Length > 0) ShowToast(what + ": перезапускаю соединение"); await ReconnectToSelected(); return; }
        _applyAsking = true; bool now; var since = _conn.ConnectedAt;
        try { int talks = 0; try { talks = (await _conn.OpenFlowsAsync(CancellationToken.None)).Talks; } catch (Exception e) when (e is IOException or System.Net.Http.HttpRequestException or OperationCanceledException) { } now = await dialogs.Confirm(ApplyTitle, ApplyText(talks), ApplyNow, ApplyLater); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { now = false; Log("WARN", "app", "Вопрос о настройке не открылся: " + e.Message); }   // another question is on the screen: nothing is cut
        finally { _applyAsking = false; }
        if (_conn.State != LinkState.On || _conn.ConnectedAt != since) return;   // a new connection has the setting already
        if (now) { await ReconnectToSelected(); return; }
        ApplyWaits = true; ShowToast("Настройка включится, когда станет тихо"); Log("INFO", "app", "Настройка ждёт тихой минуты: через VPN идут данные");
        _ = Task.Run(async () =>
        {   // a move to another server of the pool ends the wait of the supervisor, not ours: the setting is still not in the running core
            try { while (ApplyWaits) { if (await _sup.WhenQuietAsync()) { _post(() => { if (ApplyWaits) _ = ReconnectToSelected(); }); return; } await Task.Delay(_sup.QuietPoll); } } catch (OperationCanceledException) { }
        });
    }
}
