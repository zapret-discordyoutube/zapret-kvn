using System.Collections.ObjectModel;
using Kvn.Services.Sharing;
namespace Kvn.Core;

/// One row of the table «Кто подключается»: time, who to whom, from where, address, what, size, result.
public sealed record ShareRow(string Time, string Direction, string Via, string Peer, string What, string Size, string Result);

/// The page «Кто подключается» (port of `ui/sharing_page.py`): who came to this computer for the update files and whom it went to. Shows whether the sharing over the local network and over the internet works, and the journal of the calls.
/// The journal lives in memory only while the program runs; addresses are not written to disk. The page reads the ready snapshot from memory every two seconds while it is on the screen.
public sealed class SharingVM : Obs
{
    public const int RowsShown = 300;
    readonly Func<ShareStatus> _status; readonly Action _clear; object? _signature;
    public ObservableCollection<ShareRow> Rows { get; } = new();
    string _line1 = "", _line2 = "", _notes = "", _summary = "";
    public string Line1 { get => _line1; private set => Set(ref _line1, value); }
    public string Line2 { get => _line2; private set => Set(ref _line2, value); }
    public string Notes { get => _notes; private set { if (Set(ref _notes, value)) Raise(nameof(HasNotes)); } }
    public bool HasNotes => _notes.Length > 0;
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public bool Empty => Rows.Count == 0;
    public Cmd ClearCmd { get; }

    public SharingVM(Func<ShareStatus> status, Action clear) { _status = status; _clear = clear; ClearCmd = new Cmd(() => { _clear(); _signature = null; Refresh(); }); Refresh(); }

    /// Reads the snapshot; the table is rebuilt only when the journal changed.
    public void Refresh()
    {
        var s = _status(); var lines = ActivityView.StatusLines(s); Line1 = lines.Count > 0 ? lines[0] : ""; Line2 = lines.Count > 1 ? lines[1] : "";
        Notes = s.Notes is { Count: > 0 } n ? string.Join("\n", n) : "";
        if (!s.Available) { Summary = ""; if (Rows.Count > 0) { Rows.Clear(); Raise(nameof(Empty)); } _signature = null; return; }
        Summary = s.Summary is null ? "" : ActivityView.SummaryText(s.Summary);
        var events = s.Events ?? Array.Empty<ShareEvent>(); var signature = (events.Count, events.Count > 0 ? events[0].When : 0.0, events.Count > 0 ? events[0].Size : 0L, events.Count > 0 ? events[0].Result : "");
        if (Equals(_signature, signature)) return; _signature = signature;
        Rows.Clear(); foreach (var e in events.Take(RowsShown)) { var t = ActivityView.RowTexts(e); Rows.Add(new ShareRow(t[0], t[1], t[2], t[3], t[4], t[5], t[6])); }
        Raise(nameof(Empty));
    }
}
