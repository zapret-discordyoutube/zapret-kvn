using System.Text.Json;
namespace Kvn.Core;

public sealed record Reading(DateTime At, double Down, double Up, int Ping);

/// One-hour sample history for the charts, plus peaks and launch count that survive a restart (stats.json).
public sealed class TrafficStats : Obs
{
    public const int Capacity = 3600;
    public sealed class Saved { public double PeakDown { get; set; } public double PeakUp { get; set; } public DateTime PeakDownAt { get; set; } public DateTime PeakUpAt { get; set; } public double TotalDownMb { get; set; } public double TotalUpMb { get; set; } public DateTime FirstLaunch { get; set; } public int Launches { get; set; } }
    readonly List<Reading> _s = new(Capacity + 8); readonly string _dir, _path; readonly bool _persist; DateTime _lastSave = DateTime.MinValue; Saved _d = new();
    public double SessionPeakDown { get; private set; } public double SessionPeakUp { get; private set; } public double SessionDownMb { get; private set; } public double SessionUpMb { get; private set; }

    public TrafficStats(string dir, bool persist)
    {
        _dir = dir; _path = Path.Combine(dir, "stats.json"); _persist = persist;
        try { if (persist && File.Exists(_path)) _d = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_path)) ?? new(); } catch { }
        if (_d.FirstLaunch == default) _d.FirstLaunch = DateTime.Now;
        _d.Launches++; Save(true);
    }
    public IReadOnlyList<Reading> Samples => _s;
    public void Add(Reading x)
    {
        _s.Add(x); if (_s.Count > Capacity) _s.RemoveRange(0, _s.Count - Capacity); bool peak = false;
        SessionPeakDown = Math.Max(SessionPeakDown, x.Down); SessionPeakUp = Math.Max(SessionPeakUp, x.Up); SessionDownMb += x.Down / 8; SessionUpMb += x.Up / 8;
        if (x.Down > _d.PeakDown) { _d.PeakDown = x.Down; _d.PeakDownAt = x.At; peak = true; }
        if (x.Up > _d.PeakUp) { _d.PeakUp = x.Up; _d.PeakUpAt = x.At; peak = true; }
        _d.TotalDownMb += x.Down / 8; _d.TotalUpMb += x.Up / 8;
        if (peak) { Raise(nameof(PeakDown), nameof(PeakUp), nameof(PeakDownWhen), nameof(PeakUpWhen)); Save(false); }
    }
    public void Save(bool force)
    {
        if (!_persist) return; if (!force && (DateTime.Now - _lastSave).TotalSeconds < 5) return;
        try { Directory.CreateDirectory(_dir); File.WriteAllText(_path, JsonSerializer.Serialize(_d)); _lastSave = DateTime.Now; } catch { }
    }
    public double PeakDown => _d.PeakDown; public double PeakUp => _d.PeakUp; public int Launches => _d.Launches; public DateTime FirstLaunch => _d.FirstLaunch;
    public double TotalDownMb => _d.TotalDownMb; public double TotalUpMb => _d.TotalUpMb;
    public string PeakDownWhen => When(_d.PeakDownAt); public string PeakUpWhen => When(_d.PeakUpAt);
    public static string When(DateTime t) => t == default ? "ещё нет" : t.Date == DateTime.Today ? $"сегодня {t:HH:mm}" : $"{t:dd.MM HH:mm}";
    public static string Bytes(double mb) => mb >= 1024 * 1024 ? $"{mb / 1024 / 1024:0.00} ТБ" : mb >= 1024 ? $"{mb / 1024:0.00} ГБ" : $"{mb:0.0} МБ";
    public (double down, double up) Average(int seconds)
    {
        var from = DateTime.Now.AddSeconds(-seconds); double d = 0, u = 0; int n = 0;
        for (int i = _s.Count - 1; i >= 0 && _s[i].At >= from; i--) { d += _s[i].Down; u += _s[i].Up; n++; }
        return n == 0 ? (0, 0) : (d / n, u / n);
    }
}
