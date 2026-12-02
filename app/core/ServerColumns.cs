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
    /// The text columns (address, SNI, city, group, services) take the free width by the weight of their usual text, but can be squeezed to their own minimum: a long address must never push the columns after it out of the window.
    /// The name keeps its fitted width as a floor (owner 2026-11-30), the short data columns are exactly as wide as their content.
    public bool Flexible => Stretch || Key is "sni" or "city" or "group" or "services";
    /// The hard minimum: the least a column is ever squeezed to (the fitted width is a preference, never a floor: when the window is narrow the table must still show every column).
    public double EffectiveMin => MinWidth;
    /// What the column wants: the width its content needs (a short data column stops there, the text columns also use it as their weight among those that share the free room).
    public double Preferred => Math.Max(MinWidth, _fit);
    public double DefaultWidth { get; }
    public bool DefaultVisible { get; }
    /// The columns that take what the others leave (the name and the address, which is where long text is): they share the free width of the window. The rest are as wide as their content needs, until the person drags one (`Manual`).
    public bool Stretch { get; }
    bool _manual;
    /// The person dragged this column: its width is then a weight like before (the whole table is frozen at the pixel widths of that moment), saved with the column. False = the column sizes itself from its content.
    public bool Manual { get => _manual; set { if (Set(ref _manual, value)) Raise(nameof(Shown)); } }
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
    public ColumnState Country { get; } = new("country", "Страна", 40, true, 40);
    public ColumnState Name { get; } = new("name", "Название", 340, true, 140, stretch: true);
    public ColumnState Proto { get; } = new("proto", "Протокол", 250, true, 104);
    public ColumnState Core { get; } = new("core", "Ядро", 78, false, 56);
    public ColumnState Address { get; } = new("address", "Адрес", 170, true, 90, stretch: true);
    public ColumnState Ping { get; } = new("ping", "Пинг", 92, true, 86);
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


    /// How the table gives a column its room (header and every row use it): the flag column and the self-sizing data columns have a plain width, the ones that take the rest (name, address) and the ones the person dragged are proportional.
    public readonly record struct ColumnSize(bool Star, double Value, double Min, double Max);
    /// The room of a column, for the header and every row (a Grid column: width, minimum, maximum). Every column but the flag is proportional, so a narrow window squeezes them all down to their minimums instead of pushing the last ones out; what keeps the
    /// table from stretching in a wide window is the MAXIMUM: a short data column never grows past what its content needs, so the free width goes to the name and the address (owner 2026-12-01: no empty strip on the right, the table always fits the window).
    public static ColumnSize SizeOf(ColumnState c) => c.Key == "country" ? new(false, c.Width, c.Width, c.Width)
        : c.Manual ? new(true, c.Width, c.MinWidth, double.PositiveInfinity)
        : c.Flexible ? new(true, Math.Max(1, c.Preferred), c.MinWidth, double.PositiveInfinity)
        : new(true, Math.Max(1, c.Preferred), c.MinWidth, Math.Max(c.MinWidth, c.Preferred));

    // Space a column needs for its content (the interface font is proportional, the address is monospaced): measured in characters, as the name column always was.
    const double HeaderPx = 6.9, HeaderExtra = 40, TextPx = 7.0, MonoPx = 7.4, PillExtra = 30;
    /// The width every self-sizing column needs for THIS list: its header and its longest usual text. It only grows while the list lives (a measurement arriving later does not make the table jump back and forth).
    public void FitAll(IReadOnlyList<ServerItem> items)
    {
        if (items.Count == 0) return;
        double Fit(string key, Func<ServerItem, string> text, double px, double extra, bool usual)
        {
            var lengths = items.Select(x => text(x)?.Length ?? 0).OrderBy(x => x).ToArray(); int n = lengths.Length;
            int len = lengths[usual ? Math.Min(n - 1, (int)Math.Ceiling(n * 0.9) - 1) : n - 1];   // the long ones (names, addresses): 9 of 10 fit; short labels: all of them
            var header = Find(key)!.Title.Length * HeaderPx + HeaderExtra; return Math.Ceiling(Math.Max(header, len * px + extra));
        }
        // the weight of a text column is capped: a very long address must not take the room of the name (names are what people read; an address can end in an ellipsis)
        void Grow(string key, double px) { var c = Find(key)!; double cap = key is "address" or "sni" ? 300 : 560; if (px > c.FitMin) c.FitMin = Math.Min(px, cap); }
        Grow("proto", Fit("proto", x => x.Proto, TextPx, PillExtra, false)); Grow("core", Fit("core", x => x.Core, TextPx, PillExtra, false));
        Grow("address", Fit("address", x => x.Address, MonoPx, 20, true));
        Grow("ping", Fit("ping", x => x.PingText, TextPx, 30, false)); Grow("toserver", Fit("toserver", x => x.ToServerText, TextPx, 16, false));
        Grow("speed", Fit("speed", x => x.SpeedText, TextPx, 16, false)); Grow("stability", Fit("stability", x => x.StabilityText, TextPx, 16, false));
        Grow("port", Fit("port", x => x.Port.ToString(), TextPx, 16, false)); Grow("transport", Fit("transport", x => x.Transport, TextPx, PillExtra, false));
        Grow("sni", Fit("sni", x => x.Sni, MonoPx, 20, true)); Grow("city", Fit("city", x => x.City, TextPx, 16, true)); Grow("group", Fit("group", x => x.Group, TextPx, 16, true)); Grow("services", Fit("services", x => x.ServicesText, TextPx, 16, true));
    }

    public IReadOnlyList<ColumnState> All =>
 new[] { Country, Name, Proto, Core, Address, Ping, ToServer, Speed, Port, Transport, Sni, City, Group, Services, Stability };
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
    public string Save() { var map = All.ToDictionary(c => c.Key, c => new Entry(Math.Round(c.Width, 1), c.Visible, c.Manual)); map[VersionKey] = new Entry(Version, false); return JsonSerializer.Serialize(map); }
    /// The saved columns carry a version (an entry no column has): a state saved before version 2 may have the core column shown only because an older build showed it, so it is hidden once on load (owner 2026-11-30: hidden by default).
    const string VersionKey = "_v"; const double Version = 3;
    public void Load(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, Entry>>(json); if (map is null) return; bool legacy = !map.TryGetValue(VersionKey, out var ver) || ver.w < 2;
            foreach (var (key, e) in map) if (Find(key) is { } c) {   // (a file before version 2 showed the core by default, a copy of the protocol: it is hidden below, once)
            if (key == "country") { if (e.w != 62 && e.w != 48) c.Width = e.w; }   // 62 and 48 were the widths of the earlier designs (defaults, not a choice): the flag column is narrower now, the gap before the name was too big   // the flag column is a plain width the person drags
            else if (e.m) { c.Width = e.w; c.Manual = true; }   // only a width the person dragged is kept (widths saved before version 3 were weights of older designs: those columns size themselves now)
             c.Visible = key == "name" || (key == "core" && legacy ? false : e.v); }
        }
        catch (JsonException) { }
    }
    public void Reset() { foreach (var c in All) { c.Width = c.DefaultWidth; c.Visible = c.DefaultVisible; c.Manual = false; } }
    public sealed record Entry(double w, bool v, bool m = false);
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
