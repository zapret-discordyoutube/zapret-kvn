namespace Kvn.Domain;

/// A process that Windows itself ended because the person signs out or switches the PC off leaves with `0x40010004` (DBG_TERMINATE_PROCESS). That is no crash of a core: until 1.0.10 every shutdown with the VPN on was written down as
/// «naive неожиданно завершился (код 1073807364)» and sent as an «engine» report (the owner's PC, 2026-12-21 and 2026-12-23).
public static class SessionEnd
{
    public const int ExitCode = 0x40010004;
    const string Words = "остановлен: Windows завершает сеанс";
    /// The line of a core that ended by itself: a crash, or the end of the Windows session.
    public static string Describe(string name, int code) => code == ExitCode ? $"{name} {Words}" : $"{name} неожиданно завершился (код {code})";
    public static bool Is(string line) => line.EndsWith(Words, StringComparison.Ordinal);
}
