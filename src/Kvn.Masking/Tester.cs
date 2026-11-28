namespace Kvn.Masking;

/// "Подбор": the freeze verdict, candidate choice, run plan and ranking (port of `masking/tester.py`). Pure: the worker runs each step through the connected tunnel and hands the sampled numbers of the tunnel's OUTER connection here.
/// FROZEN = bytes stop >= 8 s at the same offset on two transfers AND a control transfer carried >= 64 KB (net4people #490, pwnnex/ByeByeVPN). FIN/RST is inconclusive; a target < 64 KB cannot show the freeze.
/// Must not expose servers: one target, sequential, jittered pauses, no fan-out, never a UDP probe of the VPN server.
public static class Tester
{
    public const int StallMs = 8_000, MinTargetBytes = 64 * 1024, SameOffsetBytes = 4 * 1024, TransfersPerCandidate = 2, TransferBytes = 256 * 1024;
    public const double SameOffsetShare = 0.25;
    public static readonly (int Min, int Max) PauseMs = (1_500, 4_000);

    public enum End { Completed, Reset, Timeout, Error }
    public sealed record Transfer(IReadOnlyList<(int AtMs, long Bytes)> Samples, End End, long? TargetBytes)
    {
        public long TotalBytes => Samples.Count == 0 ? 0 : Samples.Max(s => s.Bytes);
        public int DurationMs => Samples.Count >= 2 ? Samples[^1].AtMs - Samples[0].AtMs : 0;
    }
    public sealed record Verdict(string Kind, long BytesPerSecond = 0, long OffsetBytes = 0, string Reason = "");   // pass | frozen | inconclusive | not_applicable

    /// (offset bytes, stall ms) of the longest pause.
    public static (long Offset, int Ms)? LongestStall(Transfer t)
    {
        if (t.Samples.Count == 0) return null;
        (long, int)? best = null; var (sinceAt, sinceBytes) = t.Samples[0];
        foreach (var (at, value) in t.Samples.Skip(1))
        {
            if (value > sinceBytes) { sinceAt = at; sinceBytes = value; continue; }
            int length = at - sinceAt;
            if (best is null || length > best.Value.Item2) best = (sinceBytes, length);
        }
        return best is { } b ? (b.Item1, b.Item2) : null;
    }

    public static bool SameOffset(long a, long b) => Math.Abs(a - b) <= Math.Max(SameOffsetBytes, (long)(Math.Max(a, b) * SameOffsetShare));

    public static Verdict Judge(IReadOnlyList<Transfer> transfers, long controlBytes)
    {
        if (transfers.Count == 0) return new("inconclusive", Reason: "нет данных");
        if (transfers.All(t => (t.TargetBytes ?? MinTargetBytes) < MinTargetBytes)) return new("not_applicable");
        var stalls = new List<(long Offset, int Ms)>();
        foreach (var t in transfers) if (LongestStall(t) is { } s && s.Ms >= StallMs && t.End != End.Completed) stalls.Add(s);
        if (stalls.Count >= 2)
        {
            var sorted = stalls.OrderBy(s => s.Offset).ThenBy(s => s.Ms).ToList(); var first = sorted[0]; var second = sorted[1];
            if (SameOffset(first.Offset, second.Offset))
            {
                if (controlBytes < MinTargetBytes) return new("inconclusive", Reason: "контрольная загрузка тоже не прошла");
                return new("frozen", OffsetBytes: (first.Offset + second.Offset) / 2);
            }
        }
        var completed = transfers.Where(t => t.End == End.Completed && t.TotalBytes >= MinTargetBytes).ToList();
        if (completed.Count > 0) return new("pass", BytesPerSecond: completed.Max(t => t.DurationMs > 0 ? t.TotalBytes * 1000 / t.DurationMs : 0));
        if (transfers.Any(t => t.End == End.Reset)) return new("inconclusive", Reason: "соединение сброшено (FIN/RST), это не заморозка");
        return new("inconclusive", Reason: "загрузка не завершилась");
    }

    /// What one candidate sets as the server's own choice while measured (and when kept).
    public sealed record Candidate(string Id, string Title, MaskingOverride Override)
    {
        public static Candidate Of(Preset p) => new(p.Id, p.Title, new MaskingOverride(OverrideKind.Custom, p.Masking));
    }

    /// Measured first: the comparison point; a working run proves the network itself is fine.
    public static readonly Candidate Baseline = new("baseline", "Без маскировки", MaskingOverride.Off);

    static bool Fits(MaskSet m, ServerShape shape)
    {
        if (shape.Core == MaskCore.Amnezia) return m.WireGuard is not null;
        if (shape.Core == MaskCore.Xray && m.Xray is { } x)
        {
            if (x.Xmux is not null) return shape.IsXhttp;
            if (x.Mux is not null) return !shape.IsMultiplexedTransport;
            if (x.Desync is not null) return shape.IsTcpStream;
            return x.Fragment is not null && shape.IsTcpStream;
        }
        if (shape.Core == MaskCore.Singbox) return m.Singbox is not null && shape.Security == "tls";
        return false;
    }

    /// The baseline, the server's `current` set when it is no preset, then the fitting presets, strongest group first. Empty when nothing can act (Hysteria2: obfs is part of the link).
    public static List<Candidate> Candidates(ServerShape shape, MaskSet? current = null, IEnumerable<Preset>? presets = null)
    {
        var fitting = (presets ?? Presets.All()).Where(p => Fits(p.Masking, shape)).OrderBy(p => p.Group).ToList();   // OrderBy is stable, like Python's sorted
        if (fitting.Count == 0) return new();
        var chosen = new List<Candidate> { Baseline };
        if (current is { IsEmpty: false } && fitting.All(p => p.Masking != current)) chosen.Add(new Candidate("current", "Сейчас", new MaskingOverride(OverrideKind.Custom, current)));
        chosen.AddRange(fitting.Select(Candidate.Of));
        return chosen;
    }

    public sealed record Step(Candidate Candidate, int Transfer, int PauseBeforeMs);
    public static List<Step> Plan(IEnumerable<Candidate> chosen, Random? rng = null)
    {
        rng ??= Random.Shared; var steps = new List<Step>();
        foreach (var c in chosen) for (int t = 1; t <= TransfersPerCandidate; t++) steps.Add(new Step(c, t, rng.Next(PauseMs.Min, PauseMs.Max + 1)));
        return steps;
    }

    /// What the runner hands back for one candidate; `Connected` false: the tunnel did not come up.
    public sealed record Measurement(Candidate Candidate, IReadOnlyList<Transfer> Transfers, int? FirstByteMs = null, bool Connected = true);
    public sealed record Ranked(Candidate Candidate, Verdict Verdict, string Reason, int? FirstByteMs = null);

    static int Order(string kind) => kind switch { "pass" => 0, "inconclusive" => 1, "not_applicable" => 2, _ => 3 };

    public static string ReasonOf(Verdict v) => v.Kind switch
    {
        "pass" => $"прошло без заморозки, {v.BytesPerSecond / 1024} КБ/с",
        "frozen" => $"заморозка на {v.OffsetBytes / 1024} КБ",
        "inconclusive" => $"не ясно: {v.Reason}",
        _ => "проверка слишком мала, чтобы увидеть заморозку",
    };

    /// Best first: passed (fastest first), then inconclusive, then frozen (later freeze first).
    public static List<Ranked> Rank(IEnumerable<(Candidate Candidate, Verdict Verdict, int? FirstByteMs)> results) =>
        results.OrderBy(r => Order(r.Verdict.Kind)).ThenByDescending(r => r.Verdict.BytesPerSecond).ThenByDescending(r => r.Verdict.OffsetBytes)
            .Select(r => new Ranked(r.Candidate, r.Verdict, ReasonOf(r.Verdict), r.FirstByteMs)).ToList();

    /// Verdicts of a whole run, best first. The control is the run itself: the most bytes any transfer carried through the same tunnel to the same target.
    public static List<Ranked> JudgeRun(IReadOnlyList<Measurement> measurements)
    {
        long control = measurements.SelectMany(m => m.Transfers).Select(t => t.TotalBytes).DefaultIfEmpty(0).Max();
        return Rank(measurements.Select(m => (m.Candidate, m.Connected ? Judge(m.Transfers, control) : new Verdict("inconclusive", Reason: "туннель не поднялся с этими настройками"), m.FirstByteMs)));
    }
}
