using System.Collections.ObjectModel;
using Kvn.Services.Migration;
namespace Kvn.Core;

/// The page «Перенос из прежнего приложения»: the person picks (or the app has found) the state file of the old Zapret KVN, enters its password if it has one, SEES what would come over and what would not, and presses «Перенести».
/// Nothing is written before that, nothing is deleted from the old data, and the import can be repeated (it replaces what an earlier import brought, never what the person added since).
public sealed class PythonImportVM : Obs, IClosable
{
    public Action? RequestClose { get; set; }
    /// Applies the plan (subscriptions, servers, favourites, settings) and returns the toast text; set by the view-model of the app.
    public Func<PythonReadResult, string>? Apply { get; set; }
    /// Opens the system file picker; set by the window (null: no picker, the path is typed or pasted).
    public Func<Task<string?>>? PickFile { get; set; }

    string _path = "", _password = "", _status = "Выберите файл состояния прежнего приложения.", _doneText = ""; bool _needsPassword, _canImport, _done; PythonReadResult? _read;
    public ObservableCollection<string> Found { get; } = new(); public ObservableCollection<KV> Summary { get; } = new(); public ObservableCollection<string> Skipped { get; } = new();
    /// One found file is already in the path box, so the list of found files is shown only when there are several.
    public bool HasFound => Found.Count > 1;
    public bool HasSkipped => Skipped.Count > 0;
    public bool HasSummary => Summary.Count > 0;
    public string Path { get => _path; set { if (Set(ref _path, value ?? "")) { _read = null; CanImport = false; } } }
    public string Password { get => _password; set => Set(ref _password, value ?? ""); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool NeedsPassword { get => _needsPassword; private set => Set(ref _needsPassword, value); }
    public bool CanImport { get => _canImport && !_done; private set { if (Set(ref _canImport, value)) Raise(nameof(ShowImport)); } }
    public bool Done { get => _done; private set { if (Set(ref _done, value)) Raise(nameof(CanImport), nameof(ShowImport), nameof(NotDone)); } }
    public bool NotDone => !_done; public bool ShowImport => _canImport && !_done;
    public string DoneText { get => _doneText; private set => Set(ref _doneText, value); }

    public Cmd ReadCmd { get; } public Cmd ImportCmd { get; } public Cmd PickCmd { get; } public Cmd UseFoundCmd { get; } public Cmd CloseCmd { get; }
    public PythonImportVM(IEnumerable<string> found)
    {
        foreach (var f in found) Found.Add(f); Raise(nameof(HasFound));
        ReadCmd = new Cmd(Read); ImportCmd = new Cmd(Import);
        PickCmd = new Cmd(async () => { if (PickFile is null) return; var chosen = await PickFile(); if (!string.IsNullOrEmpty(chosen)) { Path = chosen; Read(); } });
        UseFoundCmd = new Cmd(o => { if (o is string p && p.Length > 0) { Path = p; Read(); } }); CloseCmd = new Cmd(() => RequestClose?.Invoke());
        if (Found.Count == 1) { Path = Found[0]; Read(); }
    }

    /// Reads the file and shows what would come over. Called by the buttons; the password is kept in this window only and never written anywhere.
    public void Read()
    {
        Summary.Clear(); Skipped.Clear(); CanImport = false; NeedsPassword = false; _read = null;
        if (Path.Trim().Length == 0) { Status = "Выберите файл состояния прежнего приложения."; Raise(nameof(HasSummary), nameof(HasSkipped)); return; }
        var r = PythonImportSession.Read(Path.Trim().Trim('"'), Password); _read = r;
        if (r.Plan is null) { Status = r.Error; NeedsPassword = r.NeedsPassword; Raise(nameof(HasSummary), nameof(HasSkipped)); return; }
        var p = r.Plan; int favourites = p.Servers.Count(s => s.Favorite);
        Summary.Add(new KV("Подписки", p.Subscriptions.Count.ToString())); Summary.Add(new KV("Серверы", $"{p.Servers.Count} (из них добавленных вручную: {p.Manual})")); Summary.Add(new KV("Избранные", favourites.ToString()));
        Summary.Add(new KV("Настройки, которые есть и тут", Kvn.Core.PythonSettingsImport.Apply(r.State!, new Settings()).ToString()));
        foreach (var line in p.Skipped) Skipped.Add(line);
        Status = $"Найдено: подписок {p.Subscriptions.Count}, серверов {p.Servers.Count}. Ничего ещё не перенесено."; CanImport = true; Raise(nameof(HasSummary), nameof(HasSkipped));
    }

    void Import()
    {
        if (_read?.Plan is null || Apply is null) return;
        try { DoneText = Apply(_read); Status = DoneText; Done = true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { Status = "Перенести не удалось: " + e.Message; }
    }
}
