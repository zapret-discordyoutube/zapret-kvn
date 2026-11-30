using System.Text.Json;
namespace Kvn.Core;

/// One column of the server table: what it is called, how wide it is, whether it is shown. Optional columns (the ones that are not in the table by default) can be added from the menu of the header.
public sealed class ColumnState : Obs
{
    public string Key { get; }
    public string Title { get; }
    public double MinWidth { get; }
    /// The width the longest usual names need (set from the list by `ServerColumns.FitName`); the column never goes narrower than this while the window has room. 0 = no fit.
    double _fit; public double FitMin { get => _fit; set { if (Set(ref _fit, value)) Raise(nameof(Shown)); } }
    public double EffectiveMin => Math.Max(MinWidth, _fit);
    public double DefaultWidth { get; }
    public bool DefaultVisible { get; }
    /// The name column takes what the others leave (star width); the rest have a width the person drags.
    public bool Stretch { get; }
    double _width; bool _visible;
    public ColumnState(string key, string title, double width, bool visible, double minWidth = 48, bool stretch = false) { Key = key; Title = title; DefaultWidth = _width = width; DefaultVisible = _visible = visible; MinWidth = minWidth; Stretch = stretch; }
    public double Width { get => _width; set { var v = Math.Clamp(value, MinWidth, 6000); if (Set(ref _width, v)) Raise(nameof(Shown)); } }
    public bool Visible { get => _visible; set { if (Set(ref _visible, value)) Raise(nameof(Shown)); } }
    /// The width the header and every row give the column: 0 when it is hidden, else the width (the name column, `Stretch`, takes what is left and uses this only as its minimum).
    public double Shown => _visible ? _width : 0;
}

/// The columns of the server table and what is remembered about them (width, shown or not). The order is fixed: the person resizes, hides and adds columns, which is what is saved in the settings.
public sealed class ServerColumns
{
    public static readonly string[] Order = { "country", "name", "proto", "core", "address", "ping", "toserver", "speed", "port", "transport", "sni", "city", "group", "services", "stability" };
    public ColumnState Country { get; } = new("country", "Страна", 48, true, 44);
    public ColumnState Name { get; } = new("name", "Название", 340, true, 140, stretch: true);
    public ColumnState Proto { get; } = new("proto", "Протокол", 250, true, 104);
    public ColumnState Core { get; } = new("core", "Ядро", 78, false, 56);
    public ColumnState Address { get; } = new("address", "Адрес", 170, true, 90);
    public ColumnState Ping { get; } = new("ping", "Пинг", 92, true, 64);
    public ColumnState ToServer { get; } = new("toserver", "До сервера", 104, true, 92);
    public ColumnState Speed { get; } = new("speed", "Скорость", 104, true, 78);
    // the ones that are added from the menu
    public ColumnState Port { get; } = new("port", "Порт", 70, false, 50);
    public ColumnState Transport { get; } = new("transport", "Транспорт", 100, false, 64);
    public ColumnState Sni { get; } = new("sni", "SNI", 170, false, 80);
    public ColumnState City { get; } = new("city", "Город", 110, false, 60);
    public ColumnState Group { get; } = new("group", "Группа", 140, false, 70);
    public ColumnState Services { get; } = new("services", "Что открывается", 150, false, 80);
    /// How long the server has held connections lately (the sessions of the last week); it comes last in the order, and shows right after the speed while the optional columns beside it are hidden.
    public ColumnState Stability { get; } = new("stability", "Стабильность", 112, true, 100);

    /// How wide the name column must be for this list: the width of the name that 90 of 100 names fit into (one very long name does not widen the column for everybody), plus the room of the mark before it, kept between a floor and a cap (owner 2026-11-30: «resize itself based on the server name but not be too long»).
    public const double NameFloor = 200, NameCap = 380, PxPerChar = 7.7, NameExtra = 44;
    public static double FitWidth(IReadOnlyList<int> lengths)
    {
        if (lengths.Count == 0) return NameFloor; var sorted = lengths.OrderBy(x => x).ToArray(); int n90 = sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(sorted.Length * 0.9) - 1)];
        return Math.Clamp(Math.Ceiling(n90 * PxPerChar + NameExtra), NameFloor, NameCap);
    }
    public void FitName(IEnumerable<string> names) => Name.FitMin = FitWidth(names.Select(x => x?.Length ?? 0).ToList());

    public IReadOnlyList<ColumnState> All => new[] { Country, Name, Proto, Core, Address, Ping, ToServer, Speed, Port, Transport, Sni, City, Group, Services, Stability };
    public ColumnState? Find(string key) => All.FirstOrDefault(c => c.Key == key);
    /// Raised after any width or visibility changed: the table writes the widths into its header and rows, the settings are saved.
    public event Action? Changed;
    int _batch; bool _pending, _structure;
    /// True when the last change touched which columns are SHOWN (not only their widths): the page then redoes the cells; a drag changes widths only and takes the light path. Read and cleared by the page.
    public bool TakeStructureChanged() { var s = _structure; _structure = false; return s; }
    /// Several changes as ONE: a drag of an edge moves up to eight column widths, and each used to raise `Changed` (a save and a re-layout apiece); now they raise it once at the end.
    public void Batch(Action changes) { _batch++; try { changes(); } finally { if (--_batch == 0 && _pending) { _pending = false; Changed?.Invoke(); } } }
    void Raised() { if (_batch > 0) _pending = true; else Changed?.Invoke(); }
    public ServerColumns() { foreach (var c in All) c.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ColumnState.Visible)) _structure = true; if (e.PropertyName is nameof(ColumnState.Shown)) Raised(); }; }

    /// `{"proto":{"w":140,"v":true}, ...}`; an unknown or broken entry is ignored, the name column cannot be hidden.
    public string Save() { var map = All.ToDictionary(c => c.Key, c => new Entry(Math.Round(c.Width, 1), c.Visible)); map[VersionKey] = new Entry(Version, false); return JsonSerializer.Serialize(map); }
    /// The saved columns carry a version (an entry no column has): a state saved before version 2 may have the core column shown only because an older build showed it, so it is hidden once on load (owner 2026-11-30: hidden by default).
    const string VersionKey = "_v"; const double Version = 2;
    public void Load(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, Entry>>(json); if (map is null) return; bool legacy = !map.TryGetValue(VersionKey, out var ver) || ver.w < Version;
            foreach (var (key, e) in map) if (Find(key) is { } c) { if (key == "core" && e.v && e.w == 78) continue;   // the first design showed the core by default (a copy of the protocol): the old default is not a choice, the column is optional now
            if (!(key == "country" && e.w == 62) && !(key == "name" && e.w is 220 or 180) && !(key == "proto" && e.w == 128)) c.Width = e.w;   // the widths of the first design (62 and 220) were defaults, not a choice: they take the new narrower ones
             c.Visible = key == "name" || (key == "core" && legacy ? false : e.v); }
        }
        catch (JsonException) { }
    }
    public void Reset() { foreach (var c in All) { c.Width = c.DefaultWidth; c.Visible = c.DefaultVisible; } }
    public sealed record Entry(double w, bool v);
}

/// Dragging the right edge of a column (owner 2026-11-29: only the RIGHT edge moves, never the left one). The room is traded between the dragged column and the ones to its right; the columns to its left are not even passed in,
/// so they cannot move, and the whole stays the same width (the table fills the window).
public static class ColumnResize
{
    /// `startW`/`minDragged`: the dragged column; `right`/`rightMin`: the shown columns to its right, in order; `dx`: how far the edge was dragged (right is positive). Returns the new width of the dragged column and of each column to its right.
    public static (double Dragged, double[] Right) Move(double startW, double minDragged, double[] right, double[] rightMin, double dx)
    {
        double sumRight = right.Sum(), sumExtra = 0; for (int i = 0; i < right.Length; i++) sumExtra += Math.Max(0, right[i] - rightMin[i]);
        double delta = Math.Clamp(dx, -(startW - minDragged), sumExtra); var result = new double[right.Length];
        for (int i = 0; i < right.Length; i++)
            result[i] = delta >= 0 ? (sumExtra > 0 ? right[i] - delta * Math.Max(0, right[i] - rightMin[i]) / sumExtra : right[i]) : right[i] + (-delta) * right[i] / sumRight;
        return (startW + delta, result);
    }
}
