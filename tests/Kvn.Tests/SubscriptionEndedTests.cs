using System.Net;
using System.Text;
using Kvn.Services;
using Kvn.Services.Reports;
using Xunit;
namespace Kvn.Tests;

/// An ended subscription is a plain word and not an error (owner 2026-12-26). The answer is the one agreed with the key service: 403 with `X-VPnBot-Outcome: access_lost`; the list is the real body of the test subscription. The same cases as Android `AccessLostTest`.
public class SubscriptionEndedTests
{
    const string Lost = "X-VPnBot-Outcome: access_lost\r\n", Service = "zapret-vpn-service: 1\r\n";
    static Library NewLibrary(out string file) { var d = Path.Combine(Path.GetTempPath(), "kvn-ended-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); file = new AppPaths(d, Path.Combine(d, "data")).StateFile; return new Library(new StateStore(file), new SubscriptionService("1.0.25")); }

    [Fact]
    public async Task The_word_of_the_service_is_told_apart_from_any_other_refusal()
    {
        using var server = new RealBodyServer(Array.Empty<byte>()) { Status = 403, ExtraHeaders = Lost + "X-VPnBot-Renew: https://bot.example/renew\r\nX-VPnBot-Renew-Web: javascript:alert(1)\r\n" }; var fetch = new SubscriptionService();
        var ended = await Assert.ThrowsAsync<SubscriptionEndedException>(() => fetch.FetchAsync(server.Url)); Assert.StartsWith("Подписка закончилась", ended.Message); Assert.DoesNotContain("403", ended.Message);
        Assert.Equal("https://bot.example/renew", ended.Renew); Assert.Equal(SubscriptionEndedException.Cabinet, ended.RenewWeb);
        // the same word with 200 and a list (other clients get dead rows that way from 28.12.2026): the list is not taken
        server.Status = null; await Assert.ThrowsAsync<SubscriptionEndedException>(() => fetch.FetchAsync(server.Url)); server.Status = 403;
        server.ExtraHeaders = "X-VPnBot-Outcome: something_else\r\n"; var other = await Assert.ThrowsAsync<SubscriptionFetchException>(() => fetch.FetchAsync(server.Url)); Assert.Contains("403", other.Message);
    }

    [RealDataFact]
    public async Task The_servers_stay_the_end_is_remembered_and_the_next_good_answer_takes_it_away()
    {
        using var server = new RealBodyServer(RealData.Body("vless")) { ExtraHeaders = Service }; var lib = NewLibrary(out var file); var sub = await lib.AddSubscriptionAsync("", server.Url);
        var before = lib.State.Servers.Select(s => s.Id).ToList(); lib.State.Servers[1].Favorite = true; lib.Select(before[2]); Assert.NotEmpty(before);
        server.Status = 403; server.ExtraHeaders = Service + Lost;
        await Assert.ThrowsAsync<SubscriptionEndedException>(() => lib.UpdateSubscriptionAsync(sub.Id));
        Assert.NotNull(sub.EndedAt); Assert.Equal(SubscriptionEndedException.Bot, sub.RenewUrl); Assert.Equal(before, lib.State.Servers.Select(s => s.Id)); Assert.True(lib.State.Servers[1].Favorite); Assert.Equal(before[2], lib.Selected?.Id);
        lib.Flush();   // the state file is written off the caller's thread
        // the next start of the program knows it
        if (OperatingSystem.IsWindows()) Assert.NotNull(new Library(new StateStore(file), new SubscriptionService()).State.Subscriptions.Single().EndedAt);
        // paid from the phone: every opening of the window asks, without the pause of a failure and without the hour of a fresh list, but not twice in a minute
        Assert.False(Library.IsDueOnOpen(sub, DateTime.UtcNow)); Assert.True(Library.IsDueOnOpen(sub, DateTime.UtcNow.AddMinutes(2))); Assert.False(Library.IsDue(sub, DateTime.UtcNow.AddMinutes(2)));
        server.Status = null; server.ExtraHeaders = Service; await lib.UpdateSubscriptionAsync(sub.Id, force: true);
        Assert.Null(sub.EndedAt); Assert.Equal("", sub.LastError); Assert.Equal(before.Count, lib.State.Servers.Count); Assert.False(Library.IsDueOnOpen(sub, DateTime.UtcNow.AddMinutes(2)));
    }

    [RealDataFact]
    public async Task Only_our_own_service_is_told_the_program_whatever_client_is_imitated()
    {
        using var server = new RealBodyServer(RealData.Body("vless")) { ExtraHeaders = Service }; var lib = NewLibrary(out _); var sub = await lib.AddSubscriptionAsync("", server.Url, configure: s => s.ClientProfile = "happ");
        Assert.DoesNotContain("X-Zapret-App", server.LastRequest);   // the link is not known as ours yet
        await lib.UpdateSubscriptionAsync(sub.Id, force: true); Assert.Contains("X-Zapret-App: windows/1.0.25", server.LastRequest); Assert.Contains("Happ/", server.LastRequest);
        sub.Service = false; await lib.UpdateSubscriptionAsync(sub.Id, force: true); 
        var stranger = new SubscriptionRequest(server.Url, "happ"); await new SubscriptionService("1.0.25").FetchAsync(stranger, FetchMode.Auto, 0); Assert.DoesNotContain("X-Zapret-App", server.LastRequest);
    }
}
