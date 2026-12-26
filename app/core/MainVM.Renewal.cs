using Kvn.Services;
namespace Kvn.Core;

/// «Подписка закончилась» (owner 2026-12-26 01:03, 01:09): a plain word instead of an error, «Продлить» opens the payment, «Обновить» asks at once whether it went through. The servers, the choice and the favourites are not touched.
public sealed partial class MainVM
{
    /// The server the big button would connect to: the current one, else the last used, else the first of the list (the same order as in `Connect`). A person who has not chosen anything yet must see the word before the press, not a failure after it.
    StoredSubscription? EndedSub => _lib is null || (CurrentServer?.StoredId ?? _lib.Selected?.Id ?? All.FirstOrDefault()?.StoredId) is not { } next ? null
        : _lib.State.Servers.FirstOrDefault(s => s.Id == next) is { SubscriptionId.Length: > 0 } stored && _lib.State.Subscriptions.FirstOrDefault(s => s.Id == stored.SubscriptionId) is { EndedAt: not null } sub ? sub : null;
    bool _previewEnded;
    /// The subscription of the chosen server ended: the panel says so, whatever the state of the connection.
    public bool HasEnded => _previewEnded || EndedSub is not null;
    public string EndedTitle => RenewalWords.Title; public string EndedHint => RenewalWords.Hint + ".";
    bool _checkingRenewed; public bool CanCheckRenewed => !_checkingRenewed; public string CheckRenewedText => _checkingRenewed ? "Проверяю…" : "Обновить";
    public Cmd RenewCmd => new(() => { if (EndedSub is { } sub) RenewSubscription(sub.Id); });
    public Cmd CheckRenewedCmd => Cmd.Async(async () => { if (EndedSub is { } sub) await CheckRenewed(sub.Id); });
    void RaiseEnded() => Raise(nameof(HasEnded), nameof(DiagnosisText), nameof(HasDiagnosis), nameof(HasRecentLines));

    /// The subscription whose payment page was opened: asked once when the person comes back to the window. No timer: a later payment is found when the window is opened, a connection is made or the schedule runs.
    string? _renewing;
    void RenewSubscription(string id)
    {
        StoredSubscription? sub; lock (_lib.State) sub = _lib.State.Subscriptions.FirstOrDefault(s => s.Id == id); if (sub is null) return;
        _renewing = id; Log("INFO", "subs", $"Подписка «{sub.Name}»: открываю страницу оплаты"); ExternalLink.Open(RenewalWords.PageOf(sub));
    }
    void AfterPayment() { if (_renewing is not { } id) return; _renewing = null; _ = CheckRenewed(id); }

    async Task CheckRenewed(string id)
    {
        if (_checkingRenewed) return; _checkingRenewed = true; Raise(nameof(CanCheckRenewed), nameof(CheckRenewedText));
        try { await UpdateSubById(id); SyncFromLibrary(); if (_lib.State.Subscriptions.FirstOrDefault(s => s.Id == id) is { EndedAt: null, LastError.Length: 0 } sub) ShowToast($"Подписка «{sub.Name}» продлена, серверы обновлены", level: "success"); }
        finally { _checkingRenewed = false; Raise(nameof(CanCheckRenewed), nameof(CheckRenewedText)); }
    }

    /// Screenshot runs only.
    public void PreviewEnded(bool on) { _previewEnded = on; RaiseEnded(); foreach (var s in Subs.Take(1)) { s.Ended = on; s.Status = on ? RenewalWords.Title : "Обновлено"; } }
}
