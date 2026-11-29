using Kvn.Cores;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The advice after a failed IPv4 connection (owner decision 2026-11-29): the decision is a pure table; whether a server has an IPv6 address is read from the REAL names (the DoH resolver the app uses for server names).
public class FamilyAdviceTests
{
    [Theory]
    [InlineData("v4", true, true, FamilyAdviceKind.SwitchOff)]
    [InlineData("v4", false, true, FamilyAdviceKind.SwitchOff)]
    [InlineData("auto", false, true, FamilyAdviceKind.NoNetworkIpv6)]
    [InlineData("auto", true, true, FamilyAdviceKind.None)]    // IPv6 was tried first: IPv4 is not the whole story
    [InlineData("v6", true, true, FamilyAdviceKind.None)]
    [InlineData("v4", true, false, FamilyAdviceKind.None)]     // the server has no IPv6: nothing to advise
    [InlineData("auto", false, false, FamilyAdviceKind.None)]
    public void The_advice_follows_the_setting_the_network_and_the_servers_addresses(string mode, bool uplink, bool server, FamilyAdviceKind expected)
        => Assert.Equal(expected, FamilyAdvice.Decide(mode, uplink, server));

    [Fact]
    public void The_texts_are_the_agreed_sentences_and_only_the_setting_case_has_a_button()
    {
        Assert.Equal("IPv4 до сервера не ответил. У сервера есть IPv6, а «IPv6 к серверу первым» выключено.", FamilyAdvice.TextOf(FamilyAdviceKind.SwitchOff));
        Assert.Equal("IPv4 до сервера не ответил. У сети сейчас нет IPv6.", FamilyAdvice.TextOf(FamilyAdviceKind.NoNetworkIpv6));
        Assert.Null(FamilyAdvice.TextOf(FamilyAdviceKind.None)); Assert.Equal("Включить IPv6 к серверу первым", FamilyAdvice.ButtonText);
    }

    [Fact]
    public void Only_a_server_that_gave_no_answer_is_an_ipv4_problem_over_every_recorded_core_message()
    {
        // the recorded core messages and the code the shared catalog gives them (corpus/runtime_errors.golden.json): the advice is for a timeout or an unclassified start failure, never for a server that answered (login, certificate, pin)
        var rows = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "runtime_errors.golden.json")))!["rows"]!.AsArray(); int yes = 0, no = 0;
        foreach (var row in rows)
        {
            var message = row!["m"]!.ToString(); if (string.IsNullOrWhiteSpace(message)) continue;   // an empty line is not a failure text: the catalog calls it unclassified, the advice ignores it
            var code = row["c"]![0]!.ToString(); bool expected = code is "TARGET_NETWORK_TIMEOUT" or "CORE_UNCLASSIFIED";
            Assert.Equal(expected, FamilyAdvice.FailureLooksLikeNoAnswer(message)); if (expected) yes++; else no++;
        }
        Assert.True(yes > 3 && no > 3, $"the corpus has {yes} no-answer rows and {no} others");
        Assert.False(FamilyAdvice.FailureLooksLikeNoAnswer(""));
    }

    [Theory]
    [InlineData("ipv6.google.com", true)]    // AAAA only
    [InlineData("ipv4.google.com", false)]   // A only
    public async Task A_real_name_is_told_to_have_ipv6_over_doh_and_never_by_plain_dns(string host, bool hasV6)
    {
        var dns = new BootstrapDns(); BootstrapResolution resolved;
        try { resolved = await dns.ResolveAsync(host, TimeSpan.FromSeconds(6), allowSystem: false); } catch (Exception e) when (e is IOException or OperationCanceledException or System.Net.Sockets.SocketException) { return; }   // no route to the trusted resolvers from here: nothing to judge
        Assert.Equal(hasV6, FamilyAdvice.HasIpv6(resolved.Addresses));
    }
}
