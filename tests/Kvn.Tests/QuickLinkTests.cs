using System.Text.Json.Nodes;
using Kvn.Core;
using Kvn.Services;
using Kvn.Swap;
using Microsoft.Win32;
using Xunit;
namespace Kvn.Tests;

/// The quick links are held to `shared/quick-links-cases.json`, the same file the Android app is held to.
public class QuickLinkTests
{
    static readonly JsonNode Shared = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped", "quick-links-cases.json")))!;
    static string[] List(JsonNode at, string key) => at[key]!.AsArray().Select(x => x!.ToString()).ToArray();

    [Fact]
    public void Every_link_is_read_as_written_for_both_apps()
    {
        foreach (var c in Shared["cases"]!.AsArray())
        {
            string? Text(string key) => c![key]?.ToString();
            QuickLink expected = Text("kind") switch { "Import" => new QuickLink.Import(Text("url")!, Text("title")), "Raw" => new QuickLink.Raw(Text("text")!), "Open" => new QuickLink.Open(Text("page")!), "Connect" => new QuickLink.Connect(), "Disconnect" => new QuickLink.Disconnect(), "Toggle" => new QuickLink.Toggle(), "Update" => new QuickLink.Update(), _ => new QuickLink.Unknown() };
            Assert.True(expected == QuickLink.Parse(Text("link")), Text("name"));
        }
    }

    [Fact]
    public void The_lists_are_the_same_as_in_the_shared_file_and_every_scheme_is_registered()
    {
        var schemes = Shared["schemes"]!; Assert.Equal(schemes["own"]!.ToString(), LinkSchemes.Own); Assert.Equal(List(schemes, "clientsRaw"), QuickLink.ClientsRaw); Assert.Equal(List(schemes, "clients"), QuickLink.Clients); Assert.Equal(List(schemes, "servers"), QuickLink.Servers);
        Assert.Equal(List(Shared, "pages"), QuickLink.Pages); Assert.Equal(QuickLink.ClientsRaw.Concat(QuickLink.Clients).Concat(QuickLink.Servers), LinkSchemes.Others);
    }

    /// The program runs with administrator rights and the text of a link comes from anywhere.
    [Fact]
    public void A_link_can_not_bring_switches_of_its_own_into_the_command_line()
    {
        var link = "zapretkvn://import?url=https%3A%2F%2Fpanel.example%2Fsub&name=%D0%98"; Assert.Equal(new[] { "--link", link }, LinkSchemes.Arguments(new[] { "--link", link }));
        Assert.Equal(new[] { "--link", link }, LinkSchemes.Arguments(new[] { "--link", link, "--uninstall", "--silent", "--purge" }));   // what a quote inside the link would make of the command line
        Assert.Empty(LinkSchemes.Arguments(new[] { "--link", "zapretkvn://x", "--do-uninstall" }.Skip(0).Select(a => a == "zapretkvn://x" ? "zapretkvn://x y" : a).ToArray())!); Assert.Empty(LinkSchemes.Arguments(new[] { "--link" })!);
        Assert.Null(LinkSchemes.Arguments(new[] { "--tray" })); Assert.Null(LinkSchemes.Arguments(Array.Empty<string>()));
        foreach (var bad in new[] { "", "https://example.com", "file:///c:/x", "--uninstall", "zapretkvn://a\"b", "zapretkvn://a\\b", "zapretkvn://a\nb", "zapretkvn://a<b", "zapretkvn://" + new string('a', 9000) }) Assert.Null(LinkSchemes.Safe(bad));
        Assert.Equal("vless://id@one.example:443?x=1#Латвия", LinkSchemes.Safe("vless://id@one.example:443?x=1#Латвия"));
        Assert.StartsWith("\"", LinkSchemes.CommandOf(@"C:\Program Files\Zapret KVN")); Assert.EndsWith("ZapretKVN.exe\" --link \"%1\"", LinkSchemes.CommandOf(@"C:\Program Files\Zapret KVN"));
    }

    [Fact]
    public void Our_scheme_is_ours_a_taken_one_stays_with_its_owner_and_the_uninstall_gives_back_only_ours()
    {
        if (!OperatingSystem.IsWindows()) return; var name = @"Software\KvnTest-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using var classes = Registry.CurrentUser.CreateSubKey(name); using (var happ = classes.CreateSubKey(@"happ\shell\open\command")) happ.SetValue("", "\"C:\\Happ\\Happ.exe\" \"%1\"");
            string Command(string scheme) { using var k = classes.OpenSubKey(scheme + @"\shell\open\command"); return k?.GetValue("") as string ?? ""; }
            var root = @"C:\Program Files\Zapret KVN"; var written = LinkSchemes.Register(root, classes); Assert.Contains("zapretkvn", written); Assert.Contains("vless", written); Assert.DoesNotContain("happ", written);
            Assert.Equal(LinkSchemes.CommandOf(root), Command("zapretkvn")); Assert.Contains("Happ.exe", Command("happ")); Assert.Empty(LinkSchemes.Register(root, classes));   // nothing to write the second time
            Assert.Contains("zapretkvn", LinkSchemes.Register(@"D:\KVN", classes)); Assert.Equal(LinkSchemes.CommandOf(@"D:\KVN"), Command("vless"));   // moved to another folder
            using (var v = classes.CreateSubKey(@"vless\shell\open\command")) v.SetValue("", "\"C:\\Other\\other.exe\" \"%1\"");   // another client took it over
            LinkSchemes.Unregister(root, classes); Assert.NotEqual("", Command("zapretkvn"));   // another copy's registration
            LinkSchemes.Unregister(@"D:\KVN", classes); Assert.Equal("", Command("zapretkvn")); Assert.Contains("other.exe", Command("vless")); Assert.Contains("Happ.exe", Command("happ"));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(name, false); }
    }
}

/// A tapped link through the real view-model: what the person is asked and what happens without an answer.
[Xunit.Collection("KVN_SHOT_DATA")]   // the data folder variable is process-wide: one after another, never in parallel
public class QuickLinkFlowTests
{
    sealed class Asking(bool answer) : IDialogs
    {
        public readonly List<(string Title, object? Vm)> Asked = new();
        public Task<bool> Confirm(string title, string text, string ok) { Asked.Add((title, null)); return Task.FromResult(answer); }
        public Task<bool> Edit(string title, object vm, string ok) { Asked.Add((title, vm)); return Task.FromResult(answer); }
        public Task Details(DetailsVM vm) => Task.CompletedTask;
    }

    [RealDataFact]
    public async Task A_link_fills_the_window_and_adds_nothing_without_a_word_and_a_page_opens()
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-ql-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data); var ask = new Asking(false); var vm = new MainVM(a => a(), persist: false) { Dialogs = ask }; var pages = new List<string>(); vm.Navigate += pages.Add;
        try
        {
            await vm.OpenLinkAsync("zapretkvn://import?url=https%3A%2F%2Fpanel.example%2Fsub&name=%D0%9C%D0%BE%D0%B9"); var form = Assert.IsType<SubVM>(ask.Asked.Single().Vm); Assert.Equal(("https://panel.example/sub", "Мой"), (form.Url, form.Name)); Assert.Equal("servers/subs", pages.Single()); Assert.Empty(vm.Subs);
            ask.Asked.Clear(); var link = RealData.ImportAll().First(x => x.node.Scheme == "vless" && !x.node.Link.Contains('\n')).node.Link; int before = vm.All.Count; await vm.OpenLinkAsync(link); Assert.Equal(link, Assert.IsType<AddServerVM>(ask.Asked.Single().Vm).Link); Assert.Equal(before, vm.All.Count);
            ask.Asked.Clear(); await vm.OpenLinkAsync("zapretkvn://disconnect"); Assert.Empty(ask.Asked); Assert.Equal(ConnState.Off, vm.State);   // off already: nothing to ask
            foreach (var page in QuickLink.Pages) { pages.Clear(); await vm.OpenLinkAsync("zapretkvn://open?page=" + page); Assert.NotEqual("", Assert.Single(pages)); }
            pages.Clear(); await vm.OpenLinkAsync("zapretkvn://uninstall"); Assert.Empty(pages); Assert.Empty(ask.Asked);
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }
}
