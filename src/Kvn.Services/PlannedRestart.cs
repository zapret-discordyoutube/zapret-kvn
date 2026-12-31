namespace Kvn.Services;

/// The entry of a line is going to restart (`state` = {"word":"reboot","at":unix seconds} of a line in `zapret-server-ids`, agreed 2026-12-31). The owner: a machine goes down only after people were led away, also the person who chose the line by hand.
/// Between ten and five minutes before it (every program at its own moment, so that one entry is not emptied in one second) new connections go to a spare line that answered a check, the open ones live on where they are. The choice of the person is kept:
/// the way back opens half an hour after the restart. The same rules as Android `PlannedRestart`.
public static class PlannedRestart
{
    public const string Word = "reboot", DropsWord = "drops", FullWord = "full"; public const int FullToMost = 3;
    public static readonly TimeSpan EarliestLead = TimeSpan.FromMinutes(10), LatestLead = TimeSpan.FromMinutes(5), Stay = TimeSpan.FromMinutes(30), Ahead = TimeSpan.FromMinutes(60);

    /// Time to go. `spread` 0..1 is the own moment of this program.
    public static bool LeaveNow(DateTime? at, DateTime now, double spread) => at is { } t && now < t + Stay && now >= t - LatestLead - (EarliestLead - LatestLead) * Math.Clamp(spread, 0, 1);
    /// Not a place to go to: it restarts within the hour or has just restarted.
    public static bool NoSpare(DateTime? at, DateTime now) => at is { } t && now >= t - Ahead && now < t + Stay;
    /// When the way back to the line is open again; null = nothing is in the way.
    public static DateTime? ClosedUntil(DateTime? at, DateTime now) => at is { } t && now >= t - EarliestLead && now < t + Stay ? t + Stay : null;
}
