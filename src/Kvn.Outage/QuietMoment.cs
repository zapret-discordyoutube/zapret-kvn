namespace Kvn.Outage;

/// Whether nobody would notice a restart of the connection right now: for a whole minute almost nothing went through it, either way. A call is about 4 KB/s and a page is far more; keep-alives and notifications of a sleeping
/// desktop stay under the limit. The app asks before a restart it wants for its own reasons (the way back to the person's server, 2026-12-31: 91 returns in one day fell 150-240 s after the failure, 66 of 1163 installs, and cut
/// calls: «3 мин. работает, потом отвал на 5-15 секунд»). Nothing known (no samples, a gap in them) is not quiet. Pure, not thread-safe.
public sealed class QuietMoment
{
    public const long WindowMs = 60_000, MaxGapMs = 10_000, MaxBytes = 64 * 1024;
    readonly Queue<(long At, double Bytes)> _samples = new(); long _since = -1, _last = -1; double _sum;

    /// One reading: the speed both ways since the last one, bytes a second.
    public void Note(double bytesPerSecond, long now)
    {
        if (_last < 0 || now < _last || now - _last > MaxGapMs) { Reset(); _since = _last = now; return; }
        double bytes = Math.Max(0, bytesPerSecond) * (now - _last) / 1000; _last = now; _samples.Enqueue((now, bytes)); _sum += bytes;
        while (_samples.Count > 0 && now - _samples.Peek().At >= WindowMs) _sum -= _samples.Dequeue().Bytes;
    }

    public void Reset() { _samples.Clear(); _sum = 0; _since = _last = -1; }

    public bool Quiet(long now) => _since >= 0 && now - _last <= MaxGapMs && now - _since >= WindowMs && _sum <= MaxBytes;
}
