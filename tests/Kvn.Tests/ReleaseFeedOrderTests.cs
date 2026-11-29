using System.Text.Json.Nodes;
using Kvn.Services.Updates; using Xunit;
namespace Kvn.Tests;

/// The release the client reads is the highest VERSION of the list, not its first entry. The list is the REAL feed of the Dev line (captured 2026-11-28, ten releases dev1..dev10);
/// the order that hid Dev 10 for a few minutes (GitHub sorted ties by tag name: dev9, dev8, ... dev2, dev10, dev1) is rebuilt by moving the real dev10 entry to where GitHub had put it.
public class ReleaseFeedOrderTests
{
    static JsonArray Feed() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "release-feed.real.json")))!.AsArray();

    [Fact]
    public void The_highest_version_is_chosen_whatever_the_order_of_the_real_list_is()
    {
        var feed = Feed(); Assert.Equal(10, feed.Count); Assert.Equal("v0.9.0-dev10", UpdateClient.NewestRelease(feed)!["tag_name"]!.ToString());
        // the incident: the string order of the tags, dev10 between dev2 and dev1
        var incident = new JsonArray(feed.OfType<JsonObject>().OrderByDescending(r => r["tag_name"]!.ToString(), StringComparer.Ordinal).Select(r => (JsonNode)JsonNode.Parse(r.ToJsonString())!).ToArray());
        Assert.Equal("v0.9.0-dev9", incident[0]!["tag_name"]!.ToString());   // the first entry of that list is the wrong one …
        Assert.Equal("v0.9.0-dev10", UpdateClient.NewestRelease(incident)!["tag_name"]!.ToString());   // … and the client still picks dev10
        var rng = new Random(2026); for (int round = 0; round < 25; round++)
        {
            var shuffled = new JsonArray(feed.OfType<JsonObject>().OrderBy(_ => rng.Next()).Select(r => (JsonNode)JsonNode.Parse(r.ToJsonString())!).ToArray());
            Assert.Equal("v0.9.0-dev10", UpdateClient.NewestRelease(shuffled)!["tag_name"]!.ToString());
        }
    }

    [Fact]
    public void A_draft_is_never_chosen_and_tag_names_read_as_four_numbers()
    {
        var feed = Feed(); var top = (JsonObject)feed[0]!; top["draft"] = true;   // the newest real release turned into a draft
        Assert.Equal("v0.9.0-dev9", UpdateClient.NewestRelease(feed)!["tag_name"]!.ToString());
        foreach (var tag in feed.OfType<JsonObject>().Select(r => r["tag_name"]!.ToString())) { var v = UpdateClient.TagVersion(tag)!; Assert.Equal(new Version(0, 9, 0, int.Parse(tag[(tag.IndexOf("-dev") + 4)..])), v); }
        Assert.Null(UpdateClient.TagVersion("nightly")); Assert.True(UpdateClient.TagVersion("v0.9.0")! > UpdateClient.TagVersion("v0.9.0-dev99")!);   // a stable release is newer than the Dev line of its number
        Assert.True(UpdateClient.TagVersion("v0.9.0-dev10")! > UpdateClient.TagVersion("v0.9.0-dev9")!);   // numbers, not strings
    }
}
