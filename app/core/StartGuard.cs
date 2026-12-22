using System.Text.Json;
namespace Kvn.Core;

/// A program that dies right after its start must not do so for ever (2026-12-22: 1.0.3 died on one PC a few seconds after «Главная» opened, inside native code no handler sees, and every new start died again).
/// Each start is written down; one that neither lived long enough nor ended by itself counts as a failed one, and the next start is a SIMPLE one: no compositor animations, no pages built ahead.
/// After a simple start that lived the full one is tried once more; the second failure keeps the simple start until the next version.
public static class StartGuard
{
    /// `Fails`: failed full starts of this version. `Open`: the start has not proved itself yet. `Simple`: how it was made. `Retry`: the next start may be a full one again.
    public sealed record State(string Version, int Fails, bool Open, bool Simple, bool Retry);
    /// A start proves itself after this long with the window in sight.
    public static readonly TimeSpan Proof = TimeSpan.FromSeconds(90);

    public static State Begin(State? last, string version)
    {
        if (last is null || last.Version != version) return new(version, 0, true, false, false);
        int fails = last.Open && !last.Simple ? last.Fails + 1 : last.Fails;
        bool simple = fails >= 2 || fails == 1 && !last.Retry;
        return new(version, fails, true, simple, false);
    }
    /// The start lived: a full one clears the count, a simple one lets the full one be tried again (once).
    public static State Lived(State now) => now with { Open = false, Fails = now.Simple ? now.Fails : 0, Retry = now.Simple && now.Fails == 1 };
    /// The person closed the program before that: not a failure, and no proof either.
    public static State Ended(State now) => now.Open ? now with { Open = false, Retry = now.Fails == 1 } : now;

    public static State? Read(string file) { try { return File.Exists(file) ? JsonSerializer.Deserialize<State>(File.ReadAllText(file)) : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; } }
    public static void Write(string file, State state) { try { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, JsonSerializer.Serialize(state)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
}

/// An exception the window framework hands to the app after a handler, a timer or a binding failed. One of them must not close the program (until 1.0.3 each one did): it is written down and the program goes on.
/// A flood means the window is broken for good: then the program ends.
public sealed class WindowFaults
{
    public const int Most = 5; public static readonly TimeSpan Within = TimeSpan.FromSeconds(10);
    readonly Queue<DateTime> _recent = new();
    public bool GoOn(DateTime now) { _recent.Enqueue(now); while (now - _recent.Peek() > Within) _recent.Dequeue(); return _recent.Count <= Most; }
}
