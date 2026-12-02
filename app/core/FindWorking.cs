using System.Collections.ObjectModel;
namespace Kvn.Core;

/// One server the search found: what is known about it and a button that connects to it.
public sealed class FoundItem : Obs
{
    public string Name { get; init; } = ""; public string Country { get; init; } = ""; public string Proto { get; init; } = ""; public string PingText { get; init; } = ""; public bool Reused { get; init; }
    public string ReusedText => Reused ? "число взято из последнего часа" : "";
    public string StabilityText { get; init; } = ""; public string StabilityKind { get; init; } = "none"; public string StabilityHint => StabilityText.Length > 0 ? "Соединение держалось: " + StabilityText : "Сюда ещё не подключались: надёжность неизвестна";
    string _speed = ""; public string SpeedText { get => _speed; set => Set(ref _speed, value); }
    public Cmd ConnectCmd { get; init; } = null!;
}

/// The page of «Найти рабочий»: what the search is doing, and the list it found (best first). Connecting happens only on a click on a row (owner decision 2026-11-30: the search never changes the server by itself).
public sealed class FindWorkingVM : Obs, IClosable
{
    public Action? RequestClose { get; set; }
    public ObservableCollection<FoundItem> Items { get; } = new();
    string _status = "Ищу…", _note = ""; bool _busy = true;
    public string Status { get => _status; set => Set(ref _status, value); }
    public string Note { get => _note; set { if (Set(ref _note, value)) Raise(nameof(HasNote)); } } public bool HasNote => _note.Length > 0;
    public bool Busy { get => _busy; set { if (Set(ref _busy, value)) Raise(nameof(NotBusy)); } } public bool NotBusy => !_busy;
    public bool HasItems => Items.Count > 0;
    public Cmd StopCmd { get; init; } = null!;
    public void Changed() => Raise(nameof(HasItems));
}
