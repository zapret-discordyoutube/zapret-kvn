namespace Kvn.Services.Diagnostics.PathTest;

/// The verdict for the attempts of one host: pure rules, no sockets and no clock; the same as the Android and Python ones.
public static class PathTestVerdicts
{
    public const double ControlMinShare = 0.5;

    public static PathHostVerdict Judge(PathTargetResult result, PathTargetResult? control)
    {
        var attempts = result.Attempts;
        List<PathAttempt> Of(PathStep step) => attempts.Where(a => a.Step == step).ToList();
        var dns = Of(PathStep.Dns); var tcp = Of(PathStep.Tcp);
        var platform = Of(PathStep.PlatformTls).Where(a => a.Outcome != PathOutcome.NotRun).ToList();
        var real = Of(PathStep.RealClient).Where(a => a.Outcome != PathOutcome.NotRun).ToList();
        bool realRan = real.Count > 0; int realAnswered = real.Count(a => a.Outcome.Answered()), platformAnswered = platform.Count(a => a.Outcome.Answered());
        PathHostVerdict V(PathVerdict value) => new(result.Target, value, realRan ? realAnswered : -1, real.Count, platformAnswered, platform.Count);

        if (dns.Count > 0 && !dns.Any(a => a.Outcome.Answered())) return V(PathVerdict.DnsFailed);
        if (tcp.Count > 0 && !tcp.Any(a => a.Outcome.Answered())) return V(ControlFails(control) ? PathVerdict.ControlAlsoFails : PathVerdict.TcpBlocked);
        if (!realRan) return V(PathVerdict.NotRun);
        if (realAnswered == real.Count)
            // the real client was served; a silent platform stack is a difference worth naming
            return V(platform.Count > 0 && platformAnswered == 0 ? PathVerdict.FingerprintDependent : PathVerdict.Ok);
        if (ControlFails(control)) return V(PathVerdict.ControlAlsoFails);
        if (realAnswered == 0)
        {
            if (platform.Count > 0 && platformAnswered == platform.Count) return V(PathVerdict.FingerprintDependent);
            int cut = real.Count(a => a.Outcome is PathOutcome.Reset or PathOutcome.Closed);
            return V(cut * 2 > real.Count ? PathVerdict.ResetAfterTcp : PathVerdict.SilentAfterTcp);
        }
        return V(PathVerdict.Intermittent);
    }

    /// The control host was measured and mostly stays silent. Not measured: no claims about the network.
    static bool ControlFails(PathTargetResult? control)
    {
        var steps = (control?.Attempts ?? Array.Empty<PathAttempt>()).Where(a => a.Step is PathStep.Tcp or PathStep.PlatformTls or PathStep.RealClient && a.Outcome != PathOutcome.NotRun).ToList();
        return steps.Count > 0 && (double)steps.Count(a => a.Outcome.Answered()) / steps.Count < ControlMinShare;
    }
}
