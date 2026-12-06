using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// What a check measured stays with the server: ping and speed are written to the state file (a few seconds after the last measurement, once) and are back after a restart and after a subscription refresh that keeps the server. REAL subscription bodies.
public class MeasuredPersistTests
{
    [RealDataFact]
    public async Task Ping_and_speed_survive_a_restart_and_a_refresh_of_the_same_subscription()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kvn-measured-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir); var file = Path.Combine(dir, "state.dat");
        string firstId, secondId;
        using var srv = new RealBodyServer(RealData.Body("vless"));   // the same subscription address for the whole test: a refresh after the restart asks it again
        {
            var lib = new Library(new StateStore(file), new SubscriptionService()); await lib.AddSubscriptionAsync("real", srv.Url);
            firstId = lib.State.Servers[0].Id; secondId = lib.State.Servers[1].Id;
            lib.SetMeasured(firstId, 123, null); lib.SetMeasured(firstId, null, 4.5); lib.SetMeasured(secondId, 9999, -1); lib.SetMeasured(lib.State.Servers[2].Id, 80, null, viaTunnel: true, legMs: 41);   // checked through a tunnel: the number and the active line's trip beside it   // a ping, then a speed of the same server; a dead one
            await Task.Delay(4500);   // the write comes a few seconds after the last measurement
            lib.Flush();              // and runs off the caller's thread: wait for it to land
        }
        var again = new Library(new StateStore(file), new SubscriptionService()); var a = again.State.Servers.First(s => s.Id == firstId); var b = again.State.Servers.First(s => s.Id == secondId);
        Assert.Equal((123, 4.5), (a.PingMs, a.SpeedMbps)); Assert.NotNull(a.MeasuredAt); Assert.Equal((9999, -1.0), (b.PingMs, b.SpeedMbps)); var c = again.State.Servers[2]; Assert.Equal((80, true, 41), (c.PingMs, c.PingViaTunnel, c.PingLegMs));
        var sub = again.State.Subscriptions[0]; await again.UpdateSubscriptionAsync(sub.Id, force: true);   // a refresh of the same list: the same servers keep what was measured
        var kept = again.State.Servers.First(s => s.Id == firstId); Assert.Equal((123, 4.5), (kept.PingMs, kept.SpeedMbps));
    }
}
