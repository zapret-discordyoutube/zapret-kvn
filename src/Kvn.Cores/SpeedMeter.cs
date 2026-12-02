namespace Kvn.Cores;

/// What one speed measurement reads from: the answer's declared length (0 when unknown) and a chunk reader (0 = end of the body; may throw).
public sealed record SpeedSource(long ContentLength, Func<CancellationToken, Task<int>> Read);

/// `Timeout`: seconds for the answer and the whole download. `Window` turns on the windowed measure of the manual test: the first `Warmup` seconds after the first byte (TCP slow start) are dropped, then `Window` seconds count;
/// `SettleMax` makes the window adaptive (see `SpeedMeter`). `PartialOnError`: a break in the middle counts as a measure of the bytes that already came (a hanging server is a slow one).
public sealed record SpeedOptions(double Timeout, long? MaxBytes = null, bool PartialOnError = false, double Warmup = 0.0, double? Window = null, double? SettleMax = null);

/// Port of `measure_download_bps` of `network/speed_test_worker.py`: the speed of one download in bytes per second, or null (nothing came, or cancelled).
/// The adaptive measure samples the byte count every 0.25 s and keeps downloading while the last second is faster than the one before by more than 10%; the answer is then the rate of the last two seconds, already settled.
/// A fixed window on a fast server caught the ramp-up itself, and the number depended on how fast the connection warmed up this time. The clock is injected so the arithmetic is proven on scripted sequences.
public static class SpeedMeter
{
    public const double MinWindowSec = 0.5, SampleSec = 0.25, SettleStepSec = 1.0, SettleTolerance = 0.10, SettledSpanSec = 2.0;
    public const int Chunk = 64 * 1024;

    /// How many bytes had been received at `moment` (linear between the samples).
    public static double BytesAt(IReadOnlyList<(double At, long Bytes)> samples, double moment)
    {
        if (moment <= samples[0].At) return samples[0].Bytes;
        for (int i = 0; i + 1 < samples.Count; i++)
        {
            var (t0, b0) = samples[i]; var (t1, b1) = samples[i + 1];
            if (moment <= t1) return t1 > t0 ? b0 + (b1 - b0) * (moment - t0) / (t1 - t0) : b1;
        }
        return samples[^1].Bytes;
    }

    /// The mean rate on `[begin, end]`, or null when the span is not covered.
    public static double? SpanRate(IReadOnlyList<(double At, long Bytes)> samples, double begin, double end)
    {
        if (samples.Count < 2 || begin < samples[0].At - 1e-9 || end - begin < MinWindowSec) return null;
        return (BytesAt(samples, end) - BytesAt(samples, begin)) / (end - begin);
    }

    public static async Task<double?> MeasureAsync(Func<CancellationToken, Task<SpeedSource>> open, SpeedOptions o, Func<double> clock, Action<double>? onFraction = null, CancellationToken cancel = default)
    {
        double start = clock(), now = start; long total = 0, firstChunkBytes = 0, markBytes = 0; double? firstByteAt = null, markAt = null;
        bool windowed = o.Window is > 0; double warmup = windowed ? Math.Max(0.0, o.Warmup) : 0.0; bool adaptive = windowed && o.SettleMax is > 0; bool settled = false;
        var samples = new List<(double At, long Bytes)>();
        try
        {
            var source = await open(cancel); long length = source.ContentLength;
            if (o.MaxBytes is { } cap and > 0) length = length > 0 ? Math.Min(length, cap) : cap;
            while (true)
            {
                int chunk = await source.Read(cancel); if (chunk <= 0) break;
                total += chunk; if (cancel.IsCancellationRequested) return null;
                now = clock(); double elapsed = now - start;
                if (firstByteAt is null) { firstByteAt = now; firstChunkBytes = total; }
                double sinceFirst = now - firstByteAt.Value;
                if (windowed && markAt is null && sinceFirst >= warmup) { markAt = now; markBytes = total; }
                // The decision to stop is made only on a fresh sample: between samples "now" would run ahead while the bytes do not.
                bool sampled = adaptive && (samples.Count == 0 || now - samples[^1].At >= SampleSec);
                if (sampled) samples.Add((now, total));
                if (onFraction is not null)
                {
                    double fraction;
                    if (windowed) { fraction = sinceFirst / (adaptive ? o.SettleMax!.Value : warmup + o.Window!.Value); if (length > 0) fraction = Math.Max(fraction, (double)total / length); fraction = Math.Min(1.0, fraction); }
                    else if (length > 0) fraction = Math.Min(1.0, (double)total / length);
                    else fraction = Math.Min(1.0, elapsed / Math.Max(o.Timeout, 0.1));
                    onFraction(fraction);
                }
                if (o.MaxBytes is > 0 && total >= o.MaxBytes) break;
                if (adaptive)
                {
                    if (sampled && markAt is not null && now - markAt.Value >= o.Window!.Value)
                    {
                        var recent = SpanRate(samples, now - SettleStepSec, now); var earlier = SpanRate(samples, now - 2 * SettleStepSec, now - SettleStepSec);
                        if (recent is not null && earlier is not null && recent <= earlier * (1.0 + SettleTolerance)) { settled = true; break; }
                    }
                    if (sinceFirst >= o.SettleMax!.Value || elapsed > o.Timeout + o.SettleMax.Value) break;
                }
                else if (windowed)
                {
                    if (markAt is not null && now - markAt.Value >= o.Window!.Value) break;
                    if (elapsed > o.Timeout + warmup + o.Window!.Value) break;
                }
                else if (elapsed > o.Timeout) break;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (cancel.IsCancellationRequested || total <= 0 || !o.PartialOnError) return null;
            now = clock();
        }
        if (total <= 0) return null;
        if (adaptive && samples.Count > 0)
        {
            // Settled: the mean of the last two seconds; broken off during the ramp-up (the file ended, the limit or the time): the last second, the most warmed-up part.
            if (samples[^1].At < now) samples.Add((now, total));
            double span = settled ? SettledSpanSec : SettleStepSec; double begin = Math.Max(samples[0].At, now - span);
            var rate = SpanRate(samples, begin, now); if (rate is > 0) return rate;
        }
        if (windowed && firstByteAt is not null)
        {
            if (markAt is not null && now - markAt.Value >= MinWindowSec && total > markBytes) return (total - markBytes) / (now - markAt.Value);
            // No window came out (the volume or the connection ended before the warm-up). The first chunk arrived AT the start of the count, not after it, so it is not in the numerator.
            // A very short answer (a couple of chunks in a row) is not the channel speed: it is divided by the whole time of the request.
            double sinceFirst = now - firstByteAt.Value;
            if (sinceFirst >= MinWindowSec && total > firstChunkBytes) return (total - firstChunkBytes) / sinceFirst;
        }
        double all = clock() - start; if (all <= 0) return null;
        return total / all;
    }
}
