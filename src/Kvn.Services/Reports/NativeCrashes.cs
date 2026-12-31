using System.Diagnostics;
using System.Globalization;
using System.Xml.Linq;
namespace Kvn.Services.Reports;

/// One crash of this program that Windows wrote down: the module that failed, the exception code and the place in the module.
public sealed record NativeCrash(DateTimeOffset At, string Version, string Module, string ModuleVersion, string Exception, string Offset)
{
    /// The version of the program that crashed, written as the program names itself: Windows says «1.0.38.0».
    public string AppVersion => System.Version.TryParse(Version, out var v) && v.Build >= 0 ? v.ToString(3) : "";

    /// `crash:native_c000027b_Microsoft.UI.Xaml.dll_1a2b3c`: the same crash has the same code on every PC with the same Windows App SDK. Outside any module Windows gives a bare address, another one at each start, so it is left out.
    /// The contract takes 64 characters after the colon: a long module name is cut, the place in the module stays whole.
    public string Code
    {
        get
        {
            if (Module == "unknown") return AppErrors.Code("crash", $"native_{Exception}_unknown") ?? "crash:native";
            string head = $"native_{Exception}_", tail = $"_{Offset}"; int room = Math.Max(0, 64 - head.Length - tail.Length);
            return AppErrors.Code("crash", head + (Module.Length > room ? Module[..room] : Module) + tail) ?? "crash:native";
        }
    }
}

/// A crash inside native code (the window framework, a video driver) ends the process past every handler of the app, so the app itself can tell nothing about it (2026-12-22: 1.0.3 died on a user's dashboard and the
/// intake had no trace). Windows writes such an end to its Application journal; the next start reads it there. Only events of THIS program file count, each one once.
public static class NativeCrashes
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(3);

    /// The events of `wevtutil … /f:xml` (event 1000 of «Application Error», one `Event` after another without a root) that belong to this program file and are newer than the last one read; oldest first.
    /// Data order of the event: 0 program, 1 its version, 2 time stamp, 3 module, 4 module version, 5 time stamp, 6 exception code, 7 offset, 8 process, 9 start time, 10 program path, 11 module path.
    public static IReadOnlyList<NativeCrash> Parse(string xml, string programPath, DateTimeOffset after)
    {
        XElement root; try { root = XElement.Parse("<r>" + xml + "</r>"); } catch (System.Xml.XmlException) { return Array.Empty<NativeCrash>(); }
        var found = new List<NativeCrash>();
        foreach (var e in root.Elements())
        {
            var time = e.Descendants().FirstOrDefault(x => x.Name.LocalName == "TimeCreated")?.Attribute("SystemTime")?.Value; var data = e.Descendants().Where(x => x.Name.LocalName == "Data").Select(x => x.Value.Trim()).ToList();
            if (data.Count < 11 || !DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) || at <= after || !string.Equals(data[10], programPath, StringComparison.OrdinalIgnoreCase)) continue;
            found.Add(new NativeCrash(at, data[1], data[3], data[4], Hex(data[6]), Hex(data[7])));
        }
        return found.OrderBy(c => c.At).ToList();
    }
    static string Hex(string v) { v = v.Trim().ToLowerInvariant(); if (v.StartsWith("0x", StringComparison.Ordinal)) v = v[2..]; v = v.TrimStart('0'); return v.Length == 0 ? "0" : v; }

    /// The crashes since the last look; the time of the newest one is kept in a small file, so none is told twice. Slow (it starts a program of Windows): never on the window thread. Never throws.
    public static IReadOnlyList<NativeCrash> TakeNew(string stateFile, string programPath, DateTimeOffset now)
    {
        try
        {
            var after = now - Window; if (File.Exists(stateFile) && DateTimeOffset.TryParse(File.ReadAllText(stateFile), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var seen) && seen > after) after = seen;
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wevtutil.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.Unicode };
            foreach (var a in new[] { "qe", "Application", "/rd:true", "/c:30", "/f:xml", "/uni:true", $"/q:*[System[Provider[@Name='Application Error'] and (EventID=1000) and TimeCreated[timediff(@SystemTime) <= {(long)Window.TotalMilliseconds}]]]" }) start.ArgumentList.Add(a);
            using var p = Process.Start(start); if (p is null) return Array.Empty<NativeCrash>();
            var reading = p.StandardOutput.ReadToEndAsync(); if (!p.WaitForExit(15000)) { try { p.Kill(); } catch (InvalidOperationException) { } return Array.Empty<NativeCrash>(); }
            var found = Parse(reading.GetAwaiter().GetResult(), programPath, after);
            if (found.Count > 0) { Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!); File.WriteAllText(stateFile, found[^1].At.ToString("O", CultureInfo.InvariantCulture)); }
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { return Array.Empty<NativeCrash>(); }
    }
}
