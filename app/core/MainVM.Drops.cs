using Kvn.Services;
namespace Kvn.Core;

/// «Сервер … временами теряет связь с частью сайтов. Перейти на другой?» (owner 2026-12-31, «Да»). The word is the service's (`LineNote.Drops`), the program counts nothing itself. Asked once for every time the word appears about the line the person is on: the
/// answer is kept with the settings and forgotten when the word is gone. The same rules as Android `DropsHint`.
public sealed partial class MainVM
{
    public static string DropsTextOf(string server) => $"Сервер «{server}» временами теряет связь с частью сайтов. Перейти на другой?";
    string _dropsLine = "", _dropsName = "";
    public bool HasDrops => _dropsLine.Length > 0; public string DropsText => HasDrops ? DropsTextOf(_dropsName) : "";
    void SetDrops(string line, string name) { if (_dropsLine == line && _dropsName == name) return; _dropsLine = line; _dropsName = name; Raise(nameof(HasDrops), nameof(DropsText)); }

    /// Looked at with every change of the line and every reading of the marks.
    void ShowDrops()
    {
        bool Drops(string id) { lock (_lib.State) return _lib.State.Servers.FirstOrDefault(s => s.Id == id) is { } s && LineNote.Of(s, _lib.State.Subscriptions) is { Drops: true }; }
        var told = Cfg.DropsTold; var still = told.Where(Drops).ToList(); if (still.Count != told.Count) Cfg.DropsTold = still;
        ShowFull();
        if (_conn.State == LinkState.On && _conn.Current is { } now && !still.Contains(now.Id) && Drops(now.Id)) SetDrops(now.Id, now.Name); else SetDrops("", "");
    }
    void AnswerDrops() { if (_dropsLine.Length > 0) Cfg.DropsTold = Cfg.DropsTold.Append(_dropsLine).Distinct().ToList(); SetDrops("", ""); }
    public Cmd DropsStayCmd => new(AnswerDrops);
    public Cmd DropsLeaveCmd => Cmd.Async(async () =>
    {
        AnswerDrops(); ShowToast("Ищу сервер, который отвечает", key: LineToast);
        if (!await _sup.LeaveDroppingAsync()) ShowToast("Другой сервер пока не ответил: остаёмся на этом", key: LineToast);
    }, e => ShowToast("Не удалось перейти: " + e.Message, key: LineToast));

    /// Picture runs only.
    public void PreviewDrops(string name) => SetDrops(name.Length > 0 ? "shot" : "", name);
    public void PreviewApplyWaits(bool on) => ApplyWaits = on;
}
