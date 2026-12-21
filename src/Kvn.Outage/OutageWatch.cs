namespace Kvn.Outage;

/// Where a check of the server itself, past the tunnel, ended.
public enum ServerCheck { NotPossible, NoConnection, NoHandshake, Answered }

/// What to do after a request through the tunnel.
public enum OutageStep
{
    /// Nothing changes.
    None,
    /// The server is silent: hold back new connections to it, check it once, tell the person and the service.
    Begin,
    /// It was dialled again after a check and still carries nothing: hold the connections back again, tell nobody twice.
    HoldAgain,
    /// It carries data again: tell the person.
    End,
}

/// A server that dies under a WORKING connection (owner 2026-12-22: «в любом случае писать, что VPN не работает, а не сыпать бесконечно, и ждать, когда сервер восстановится»). Pure rules: no clock, no network, no core, no window; the caller
/// passes the time and carries out the answers. The Android twin is `io.github.zapretkvn.outage.OutageWatch`; both are held to the same cases, `shared/outage-cases.json` (the outage of 2026-12-22 as the owner's PC recorded it).
public sealed class OutageWatch
{
    /// At every such check the line is tried for real even if the server did not answer the check: some servers answer only the core's own disguised handshake.
    public const int RealTryEvery = 4;

    /// The pause before check number `n` (from 0): 10, 20, 40 s, then a minute.
    public static TimeSpan CheckAfter(int n) => TimeSpan.FromSeconds(n switch { <= 0 => 10, 1 => 20, 2 => 40, _ => 60 });

    public bool Silent { get; private set; }
    /// Checks planned since the silence began.
    public int Checks { get; private set; }
    public DateTime? NextCheck { get; private set; }

    /// The result of a request through the tunnel. `failingFor`: how long such requests have failed; `limit`: how long they may; `leaving`: the app is about to take another server, so there is nothing to wait for; `held`: new connections to the
    /// server are held back now.
    public OutageStep OnTunnelRequest(bool answered, bool trafficFlows, TimeSpan failingFor, TimeSpan limit, bool leaving, bool held)
    {
        if (answered || trafficFlows) return Reset() ? OutageStep.End : OutageStep.None;
        if (leaving) return OutageStep.None;
        if (Silent) return held ? OutageStep.None : OutageStep.HoldAgain;
        if (failingFor < limit) return OutageStep.None;
        Silent = true; Checks = 0; return OutageStep.Begin;
    }

    public void PlanCheck(DateTime now) => NextCheck = now + CheckAfter(Checks++);
    public bool CheckDue(DateTime now) => Silent && NextCheck is { } at && now >= at;

    /// The result of a due check: true = let the connections through again, the next request through the tunnel decides; false = the next check is planned.
    public bool OnCheck(ServerCheck result, DateTime now)
    {
        if (result is ServerCheck.Answered or ServerCheck.NotPossible || Checks % RealTryEvery == 0) return true;
        PlanCheck(now); return false;
    }

    /// Another server, or no connection: whatever was silent is over. True when something was.
    public bool Reset() { bool was = Silent; Silent = false; Checks = 0; NextCheck = null; return was; }
}
