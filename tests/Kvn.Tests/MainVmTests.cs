using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The view-model of the whole app starts and wires its pages on an empty data folder, the way a screenshot run does (no TUN, no system proxy, nothing persisted): a missing wire shows here, not as a crash at launch.
public class MainVmTests
{
    [Fact]
    public void The_main_view_model_starts_on_an_empty_data_folder_and_every_page_model_is_there()
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-vm-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data);
        try
        {
            MainVM vm;
            try { vm = new MainVM(a => a(), persist: false); }
            catch (Exception e) { throw new Xunit.Sdk.XunitException(e.GetType().Name + ": " + e.Message + "\n" + string.Join("\n", (e.StackTrace ?? "").Split('\n').Select(l => l.Trim().Replace("at ", "in ")).Take(12))); }
            Assert.NotNull(vm.Sharing); Assert.Equal("Раздача ещё не запускалась: она стартует через минуту после запуска программы.", vm.Sharing.Line1); Assert.True(vm.Sharing.Empty); Assert.True(vm.Cfg.ShareUpdatesLan); Assert.False(vm.Cfg.ShareUpdatesInternet);   // a test run never opens a port: no service
            Assert.NotNull(vm.Services); Assert.Equal(new[] { "ai", "youtube", "telegram" }, vm.Services.Rows.Select(r => r.Id));
            Assert.NotNull(vm.Masking); Assert.NotNull(vm.History); Assert.NotNull(vm.Updates); Assert.NotNull(vm.Zapret); Assert.NotNull(vm.Routing);
            Assert.All(vm.Services.Rows, r => Assert.False(r.Enabled));   // nothing ticked in a fresh template
            vm.Shutdown();
        }
        finally { Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }
}

/// Ctrl+V anywhere, through the real view-model on an empty data folder with the REAL nodes of the test subscription. Only the dialog window is replaced (it records what it was asked to show and answers what the person would).
public class PasteFlowTests
{
    sealed class RecordingDialogs(bool confirm) : IDialogs
    {
        public bool Answer = confirm;
        public readonly List<(string Title, object Vm)> Asked = new(); public int DetailsShown;
        public Task<bool> Confirm(string title, string text, string ok) => Task.FromResult(Answer);
        public Task<bool> Edit(string title, object vm, string ok) { Asked.Add((title, vm)); return Task.FromResult(Answer); }
        public Task Details(DetailsVM vm) { DetailsShown++; return Task.CompletedTask; }
    }

    static (MainVM Vm, string Data) Make(RecordingDialogs dialogs)
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-paste-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data);
        var vm = new MainVM(a => a(), persist: false) { Dialogs = dialogs }; return (vm, data);
    }

    [RealDataFact]
    public async Task A_pasted_real_link_opens_the_add_window_prefilled_and_confirming_adds_the_server_ordinary_text_does_nothing()
    {
        var dialogs = new RecordingDialogs(confirm: true); var (vm, data) = Make(dialogs);
        try
        {
            var link = RealData.ImportAll().First(x => x.node.Scheme == "vless" && !x.node.Link.Contains('\n')).node.Link; int before = vm.All.Count;
            Assert.False(await vm.PasteAsync("просто текст из буфера")); Assert.Empty(dialogs.Asked);
            Assert.True(await vm.PasteAsync(link)); var asked = Assert.Single(dialogs.Asked); var form = Assert.IsType<AddServerVM>(asked.Vm); Assert.Equal(link, form.Link);
            Assert.Equal(before + 1, vm.All.Count);
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }

    [RealDataFact]
    public async Task Several_pasted_links_of_different_protocols_are_added_together_and_a_cancelled_window_adds_nothing()
    {
        var cancel = new RecordingDialogs(confirm: false); var (vm, data) = Make(cancel);
        try
        {
            var links = RealData.ImportAll().Where(x => !x.node.Link.Contains('\n') && x.node.Link.Length > 0).GroupBy(x => x.node.Scheme).Select(g => g.First().node.Link).ToList(); Assert.True(links.Count >= 2, "the real subscription should have at least two schemes");
            int before = vm.All.Count; Assert.True(await vm.PasteAsync(string.Join("\n", links))); Assert.Equal(before, vm.All.Count); Assert.Equal(links.Count, ((AddServerVM)cancel.Asked.Single().Vm).Link.Split('\n').Length);
            var accept = new RecordingDialogs(confirm: true); vm.Dialogs = accept; Assert.True(await vm.PasteAsync(string.Join("\n", links))); Assert.Equal(before + links.Count, vm.All.Count);
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }

    [RealDataFact]
    public async Task A_pasted_subscription_address_opens_the_subscription_window_and_the_details_window_opens_for_a_real_server()
    {
        var dialogs = new RecordingDialogs(confirm: false); var (vm, data) = Make(dialogs);
        try
        {
            Assert.True(await vm.PasteAsync("https://example.org/sub/token-for-the-test")); var asked = Assert.Single(dialogs.Asked); Assert.Equal("https://example.org/sub/token-for-the-test", Assert.IsType<SubVM>(asked.Vm).Url); Assert.Empty(vm.Subs);
            dialogs.Answer = true; Assert.True(await vm.PasteAsync(RealData.ImportAll().First(x => x.node.Scheme == "vless" && !x.node.Link.Contains('\n')).node.Link)); await vm.ShowServerDetails(vm.All.First()); Assert.Equal(1, dialogs.DetailsShown);
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }
}
