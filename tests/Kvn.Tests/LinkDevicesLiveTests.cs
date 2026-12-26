using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Services;
using Xunit;
namespace Kvn.Tests;

/// The device binding against the LIVE service and the test person of vpnbot (the doors are public since 2026-12-26). Two runs with a change of the links between them:
/// `KVN_LIVE_DEVICES=bind` binds this "PC" by the links that work now and keeps the state, `KVN_LIVE_DEVICES=follow` takes the state up after the links were changed.
/// `KVN_LIVE_LINKS` = the JSON file with the links, `KVN_LIVE_STATE` = where the state goes (private: it holds links and the key), `KVN_LIVE_LOG` = the report. Neither a link nor a key is ever printed: only counts and words of the contract.
[Collection("LinkDevices")]
public class LinkDevicesLiveTests
{
    static readonly string[] Keys = { "vless_subscription_url", "hysteria2_subscription_url", "naive_subscription_url" };
    static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";
    static void Say(string line) => File.AppendAllText(Env("KVN_LIVE_LOG"), line + "\n");
    static JsonNode Links() => JsonNode.Parse(File.ReadAllText(Env("KVN_LIVE_LINKS")))!;
    static Library Fresh() => new(new StateStore(Path.Combine(Path.GetTempPath(), "kvn-live-" + Guid.NewGuid().ToString("N")[..8], "state.dat")), new SubscriptionService());
    static string Told(int status, string body) { try { return status + " " + (JsonNode.Parse(body) is JsonObject o ? string.Join(",", o.Select(kv => kv.Key is "reason" or "schema" ? kv.Key + "=" + kv.Value : kv.Key)) : "no object"); } catch (JsonException) { return status + " not json"; } }

    [Fact]
    public async Task A_device_is_bound_by_the_links_that_work()
    {
        if (Env("KVN_LIVE_DEVICES") != "bind") return;
        Assert.False(File.Exists(Env("KVN_LIVE_STATE")), "the state is there already: a second binding would be one more device in the person's list");
        var links = Links(); var first = links[Keys[0]]!.ToString(); var our = OurLink.Of(first); Assert.True(our is not null); var http = new SubscriptionService().Http;

        // the refusals, with made-up values of the right shape
        var path = new Uri(first).AbsolutePath.Split('/'); path[^1] = new string('x', path[^1].Length); var madeUp = our!.Origin + string.Join("/", path);
        var bad = await http.OwnServiceAsync(HttpMethod.Post, our.Origin + "/devices/v1/bind", "", new JsonObject { ["schema"] = 1, ["link"] = madeUp, ["platform"] = "windows" }.ToJsonString(), 0, default); Say("bind, made-up link: " + (bad is { } b ? Told(b.Status, b.Body) : "no answer"));
        var stranger = await http.OwnServiceAsync(HttpMethod.Get, our.Origin + "/devices/v1/links", new string('A', 43), null, 0, default); Say("links, made-up key: " + (stranger is { } s ? Told(s.Status, s.Body) + " -> " + LinkDevices.Parse(s.Status, s.Body).Reply : "no answer"));

        LinkDevices.Live = true; var lib = Fresh();
        foreach (var key in Keys)
        {
            var sub = await lib.AddSubscriptionAsync(key.Split('_')[0], links[key]!.ToString());
            Say($"{sub.Name}: servers {lib.State.Servers.Count(x => x.SubscriptionId == sub.Id)}, service {sub.Service}, bound {sub.DeviceCredential.Length > 0}, slot {sub.LinkSlot?.ToString() ?? "-"}");
        }
        Say("keys of this device: " + lib.State.Subscriptions.Select(x => x.DeviceCredential).Distinct().Count());
        File.WriteAllBytes(Env("KVN_LIVE_STATE"), StateStore.Serialize(lib.State)); if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Env("KVN_LIVE_STATE"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        foreach (var sub in lib.State.Subscriptions)
        {
            var before = sub.Url; var outcome = await lib.UpdateSubscriptionAsync(sub.Id, force: true); Say($"{sub.Name}: refreshed {outcome.Success}, the same link {LinkDevices.SameLink(before, sub.Url)}, slot {sub.LinkSlot?.ToString() ?? "-"}, removed {outcome.Removed}");
        }
        var answer = await new LinkDevicesClient(http).LinksAsync(our.Origin, lib.State.Subscriptions[0].DeviceCredential, 0, default); Say($"links: {answer.Reply}, " + string.Join(" ", answer.Links.Select(l => $"{l.Product}/{l.Slot}")));
        File.WriteAllBytes(Env("KVN_LIVE_STATE"), StateStore.Serialize(lib.State));
        Assert.True(lib.State.Subscriptions.All(x => x.DeviceCredential.Length > 0), "every subscription is bound"); Assert.True(lib.State.Subscriptions.Select(x => x.DeviceCredential).Distinct().Count() == 1, "one person is one device");
    }

    [Fact]
    public async Task The_links_changed_in_the_bot_are_taken_by_themselves_and_an_unbound_program_keeps_its_servers()
    {
        if (Env("KVN_LIVE_DEVICES") != "follow") return;
        LibraryState Saved() => JsonSerializer.Deserialize<LibraryState>(File.ReadAllBytes(Env("KVN_LIVE_STATE")))!; Library With(LibraryState state) { var lib = Fresh(); lib.State.Subscriptions.AddRange(state.Subscriptions); lib.State.Servers.AddRange(state.Servers); return lib; }
        var links = Links(); var failed = new List<string>();

        // a program without a binding: the answer to the replaced link is a message, never a list
        LinkDevices.Live = false; var old = With(Saved());
        foreach (var sub in old.State.Subscriptions)
        {
            int before = old.State.Servers.Count(x => x.SubscriptionId == sub.Id); string said; try { await old.UpdateSubscriptionAsync(sub.Id, force: true); said = "answered"; } catch (SubscriptionFetchException e) { said = e.GetType().Name + ": " + e.Message; }
            int after = old.State.Servers.Count(x => x.SubscriptionId == sub.Id); Say($"unbound {sub.Name}: {said}; servers {before} -> {after}"); if (before != after || said == "answered") failed.Add("unbound " + sub.Name);
        }

        LinkDevices.Live = true; var bound = With(Saved());
        foreach (var sub in bound.State.Subscriptions)
        {
            var url = sub.Url; int before = bound.State.Servers.Count(x => x.SubscriptionId == sub.Id); var outcome = await bound.UpdateSubscriptionAsync(sub.Id, force: true); bool taken = !LinkDevices.SameLink(url, sub.Url), right = LinkDevices.SameLink(sub.Url, links[sub.Name + "_subscription_url"]!.ToString());
            Say($"bound {sub.Name}: refreshed {outcome.Success}, new link taken {taken}, it is the reissued one {right}, servers {before} -> {bound.State.Servers.Count(x => x.SubscriptionId == sub.Id)}, removed {outcome.Removed}"); if (!taken || !right || !outcome.Success) failed.Add("bound " + sub.Name);
        }
        Assert.True(failed.Count == 0, string.Join(", ", failed));
    }
}
