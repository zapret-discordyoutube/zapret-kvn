using System.Text.Json;
namespace Kvn.Core;

/// One column of the server table: what it is called, how wide it is, whether it is shown. Optional columns (the ones that are not in the table by default) can be added from the menu of the header.
public sealed class ColumnState : Obs
{
    public string Key { get; }
    public string Title { get; }
    public double MinWidth { get; }
    public double DefaultWidth { get; }
    public bool DefaultVisible { get; }
    /// The name column takes what the others leave (star width); the rest have a width the person drags.
    public bool Stretch { get; }
    double _width; bool _visible;
    public ColumnState(string key, string title, double width, bool visible, double minWidth = 48, bool stretch = false) { Key = key; Title = title; DefaultWidth = _width = width; DefaultVisible = _visible = visible; MinWidth = minWidth; Stretch = stretch; }
    public double Width { get => _width; set { var v = Math.Clamp(value, MinWidth, 900); if (Set(ref _width, v)) Raise(nameof(Shown)); } }
    public bool Visible { get => _visible; set { if (Set(ref _visible, value)) Raise(nameof(Shown)); } }
    /// The width the header and every row give the column: 0 when it is hidden, else the width (the name column, `Stretch`, takes what is left and uses this only as its minimum).
    public double Shown => _visible ? _width : 0;
}

/// The columns of the server table and what is remembered about them (width, shown or not). The order is fixed: the person resizes, hides and adds columns, which is what is saved in the settings.
public sealed class ServerColumns
{
    public static readonly string[] Order = { "country", "name", "proto", "core", "address", "ping", "speed", "port", "transport", "sni", "city", "group", "services" };
    public ColumnState Country { get; } = new("country", "Страна", 48, true, 44);
    public ColumnState Name { get; } = new("name", "Название", 340, true, 140, stretch: true);
    public ColumnState Proto { get; } = new("proto", "Протокол", 128, true, 70);
    public ColumnState Core { get; } = new("core", "Ядро", 78, true, 56);
    public ColumnState Address { get; } = new("address", "Адрес", 170, true, 90);
    public ColumnState Ping { get; } = new("ping", "Пинг", 92, true, 64);
    public ColumnState Speed { get; } = new("speed", "Скорость", 104, true, 70);
    // the ones that are added from the menu
    public ColumnState Port { get; } = new("port", "Порт", 70, false, 50);
    public ColumnState Transport { get; } = new("transport", "Транспорт", 100, false, 64);
    public ColumnState Sni { get; } = new("sni", "SNI", 170, false, 80);
    public ColumnState City { get; } = new("city", "Город", 110, false, 60);
    public ColumnState Group { get; } = new("group", "Группа", 140, false, 70);
    public ColumnState Services { get; } = new("services", "Что открывается", 150, false, 80);

    public IReadOnlyList<ColumnState> All => new[] { Country, Name, Proto, Core, Address, Ping, Speed, Port, Transport, Sni, City, Group, Services };
    public ColumnState? Find(string key) => All.FirstOrDefault(c => c.Key == key);
    /// Raised after any width or visibility changed: the table writes the widths into its header and rows, the settings are saved.
    public event Action? Changed;
    public ServerColumns() { foreach (var c in All) c.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(ColumnState.Shown)) Changed?.Invoke(); }; }

    /// `{"proto":{"w":140,"v":true}, ...}`; an unknown or broken entry is ignored, the name column cannot be hidden.
    public string Save() => JsonSerializer.Serialize(All.ToDictionary(c => c.Key, c => new Entry(Math.Round(c.Width, 1), c.Visible)));
    public void Load(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, Entry>>(json); if (map is null) return;
            foreach (var (key, e) in map) if (Find(key) is { } c) { if (!(key == "country" && e.w == 62) && !(key == "name" && e.w is 220 or 180)) c.Width = e.w;   // the widths of the first design (62 and 220) were defaults, not a choice: they take the new narrower ones
             c.Visible = key == "name" || e.v; }
        }
        catch (JsonException) { }
    }
    public void Reset() { foreach (var c in All) { c.Width = c.DefaultWidth; c.Visible = c.DefaultVisible; } }
    public sealed record Entry(double w, bool v);
}
