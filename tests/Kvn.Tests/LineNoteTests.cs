using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Kvn.Services;
using Kvn.Services.Reports;
using Kvn.Slots;
using Xunit;
namespace Kvn.Tests;

/// A line only the person may choose (`egress_scope` = "ru_only" in `zapret-server-ids`, vpnbot 2026-12-27) on the real list of the test person, with the header packed the way the service packs it.
public class LineNoteTests
{
    const string Short = "только российские сайты, YouTube и ChatGPT не откроются", Full = "Для сайтов, которым нужен российский адрес. Для YouTube выберите другую страну.";
    static string Pack(JsonObject map) { using var packed = new MemoryStream(); using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) z.Write(Encoding.UTF8.GetBytes(map.ToJsonString())); return Convert.ToBase64String(packed.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
    static JsonObject Entry(string? scope = null, JsonNode? note = null) { var e = new JsonObject { ["server_id"] = "srv", ["product"] = "vless", ["weight"] = 0 }; if (scope is not null) e["egress_scope"] = scope; if (note is not null) e["note"] = note; return e; }
    static JsonObject Words() => new() { ["code"] = "ru_only", ["short"] = Short, ["full"] = Full };

    [Fact]
    public void The_words_and_the_flag_are_read_and_a_wrong_shape_is_no_flag()
    {
        var read = ReportContract.ParseLineNotes(Pack(new JsonObject { ["ru"] = Entry("ru_only", Words()), ["flag"] = Entry("ru_only"), ["said"] = Entry(null, new JsonObject { ["short"] = " a\n b " }), ["plain"] = Entry(), ["other"] = Entry("all"), ["bad"] = Entry(null, "text"), ["none"] = new JsonObject { ["egress_scope"] = "ru_only" } }));
        Assert.Equal(new[] { "flag", "ru", "said" }, read.Keys.Order()); Assert.Equal(new LineNote(true, Short, Full), read["ru"]); Assert.Equal(new LineNote(true, "", ""), read["flag"]); Assert.Equal(new LineNote(false, "a b", ""), read["said"]);
        Assert.Empty(ReportContract.ParseLineNotes("garbage")); Assert.Empty(ReportContract.ParseLineNotes(null));
    }

    /// The word of 2026-12-28 about UDP: a line without words has a note too, another protocol word is no UDP. The plan of the real test key follows it.
    [Fact]
    public void A_line_whose_exit_takes_UDP_says_so_and_every_other_one_does_not()
    {
        static JsonObject With(string? udp) { var e = Entry(); if (udp is not null) e["udp"] = udp; return e; }
        var read = ReportContract.ParseLineNotes(Pack(new JsonObject { ["takes"] = With("uot2-own"), ["another"] = With("uot2"), ["silent"] = With(null) }));
        Assert.Equal(new LineNote(false, "", "", Packets: true), Assert.Single(read).Value);
        var line = new StoredServer { Id = "a", Name = "takes", ProviderName = "takes", SubscriptionId = "sub" }; var subs = new[] { new StoredSubscription { Id = "sub", LineNotes = read } };
        Assert.True(LineNote.TakesPackets(line, subs)); Assert.False(LineNote.TakesPackets(new StoredServer { Id = "b", Name = "silent", ProviderName = "silent", SubscriptionId = "sub" }, subs));
    }

    [RealDataFact]
    public void The_app_never_takes_it_by_itself_even_when_nothing_else_is_left()
    {
        var servers = Kvn.Import.SubscriptionPayload.Parse(RealData.Body("vless")).Item1.Take(12).Select((x, i) => new StoredServer { Id = "s" + i, Name = x.Name, ProviderName = x.Name, Server = x.Server, Port = x.Port, Scheme = x.Scheme, SubscriptionId = "sub" }).ToList(); Assert.True(servers.Count > 5);
        var ru = servers[3]; var sub = new StoredSubscription { Id = "sub", LineNotes = { [ru.ProviderName] = new LineNote(true, Short, Full) } }; var subs = new[] { sub };
        Assert.True(LineNote.OnlyByHand(ru, subs)); Assert.False(LineNote.OnlyByHand(servers[0], subs)); Assert.Equal(Short, LineNote.Of(ru, subs)!.Short);
        // the fastest one by the ping, and still not a candidate of the speed check; the only one left, and still nobody
        var nodes = servers.Select((s, i) => new SmartNode(s.Id, s.Name, s.Server, s == ru ? 90 : 5, s == ru ? 3 : 100, true, i, OnlyByHand: LineNote.OnlyByHand(s, subs))).ToList();
        Assert.DoesNotContain(SmartSwitch.SelectCandidates(nodes, servers[0].Id, new SmartSwitchState(), 0), n => n.Id == ru.Id); Assert.Empty(SmartSwitch.SelectCandidates(nodes.Where(n => n.Id == ru.Id), servers[0].Id, new SmartSwitchState(), 0));
        var pair = new[] { servers[0], ru }; Assert.Null(ConnectionSupervisor.PickNext(pair, servers[0].Id, _ => new ServerHealth(3, true, 90), new LineBook(), marked: new HashSet<string> { ru.Id }));
        // «Авто» of a service, but the person's own pin on it holds
        var slot = new SlotNode(ru.Id, ru.Server, Kvn.Domain.ProtocolCore.Xray, true, Full: true); Assert.Null(SlotAssigner.Assign(new[] { "youtube" }, new[] { slot }, null, new Dictionary<string, string>())[0].Node);
        Assert.Equal(ru.Id, SlotAssigner.Assign(new[] { "youtube" }, new[] { slot }, null, new Dictionary<string, string> { ["youtube"] = ru.Id })[0].Node?.Id);
    }

    /// «full» of 2026-12-31: since when, and up to three server ids with room; without them the word says nothing. The same cases as Android `LineScopesTest`.
    [Fact]
    public void A_server_without_room_names_the_servers_that_have_some()
    {
        static Dictionary<string, LineNote> Read(string state) => ReportContract.ParseLineNotes(Pack((JsonObject)JsonNode.Parse($$$"""{"line":{"server_id":"b","product":"vless","state":{{{state}}}}}""")!));
        var note = Assert.Single(Read("""{"word":"full","at":1798750000,"to":["tuzip","bifag","tuzip","sokid","fourth"]}""")).Value; Assert.Equal((1798750000L, "tuzip bifag sokid", 0L, false), (note.FullAt, note.FullTo, note.RestartAt, note.Drops));
        foreach (var spoilt in new[] { """{"word":"full","at":1798750000}""", """{"word":"full","at":1798750000,"to":[]}""", """{"word":"full","at":1798750000,"to":[7,null]}""", """{"word":"full","to":["tuzip"]}""", """{"word":"full","at":"now","to":["tuzip"]}""" }) Assert.Empty(Read(spoilt));
    }

    [Fact]
    public void Room_is_offered_once_a_case_and_once_a_day()
    {
        const long evening = 1_798_740_000_000, hour = 3_600_000; var told = $"100 a|{evening}";
        Assert.True(Kvn.Core.MainVM.MayOfferRoom("", "a", 100, evening)); Assert.False(Kvn.Core.MainVM.MayOfferRoom(told, "a", 100, evening + 30 * hour)); Assert.False(Kvn.Core.MainVM.MayOfferRoom(told, "c", 200, evening + 3 * hour)); Assert.True(Kvn.Core.MainVM.MayOfferRoom(told, "a", 300, evening + 24 * hour));
        Assert.Equal("Сервер сейчас переполнен, скорость может быть низкой. Перейти на Hosilang (Финляндия)?", Kvn.Core.MainVM.FullTextOf("Hosilang", "Финляндия"));
    }
}
