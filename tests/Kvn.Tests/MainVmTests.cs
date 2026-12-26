using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The view-model of the whole app starts and wires its pages on an empty data folder, the way a screenshot run does (no TUN, no system proxy, nothing persisted): a missing wire shows here, not as a crash at launch.
[Xunit.Collection("KVN_SHOT_DATA")]   // these tests set the same process-wide variable for the data folder: one after another, never in parallel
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
            Assert.NotNull(vm.Services); Assert.Equal(Kvn.Slots.SlotCatalog.BuiltIn.Select(x => x.Id), vm.Services.Rows.Select(r => r.Id)); Assert.Equal(new[] { "openai", "anthropic", "gemini", "otherai", "youtube", "telegram" }, vm.Services.Rows.Take(6).Select(r => r.Id));
            Assert.NotNull(vm.Masking); Assert.NotNull(vm.History); Assert.NotNull(vm.Updates); Assert.NotNull(vm.Zapret); Assert.NotNull(vm.Routing);
            Assert.All(vm.Services.Rows, r => Assert.False(r.Enabled));   // nothing ticked in a fresh template
            vm.Shutdown();
        }
        finally { Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }
}

/// Ctrl+V anywhere, through the real view-model on an empty data folder with the REAL nodes of the test subscription. Only the dialog window is replaced (it records what it was asked to show and answers what the person would).
[Xunit.Collection("KVN_SHOT_DATA")]   // these tests set the same process-wide variable for the data folder: one after another, never in parallel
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
    public async Task The_star_of_a_row_toggles_the_favourite_of_that_very_server_and_the_choice_survives_a_rebuild_from_the_library()
    {
        var accept = new RecordingDialogs(confirm: true); var (vm, data) = Make(accept);
        try
        {
            var links = RealData.ImportAll().Where(x => !x.node.Link.Contains('\n') && x.node.Link.Length > 0).GroupBy(x => x.node.Scheme).Select(g => g.First().node.Link).ToList(); Assert.True(links.Count >= 2);
            Assert.True(await vm.PasteAsync(string.Join("\n", links))); var id = vm.All[^1].StoredId; Assert.False(vm.All.First(x => x.StoredId == id).Favorite);
            vm.ToggleFavoriteCmd.Execute(vm.All.First(x => x.StoredId == id)); Assert.True(vm.All.First(x => x.StoredId == id).Favorite);
            vm.SyncFromLibrary(); Assert.True(vm.All.First(x => x.StoredId == id).Favorite); Assert.Contains(vm.Top, x => x.StoredId == id);   // it also shows in «Избранное»
            vm.ToggleFavoriteCmd.Execute(vm.All.First(x => x.StoredId == id)); vm.SyncFromLibrary(); Assert.False(vm.All.First(x => x.StoredId == id).Favorite);
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }

    [RealDataFact]
    public async Task A_rebuild_of_the_server_table_keeps_the_rows_and_only_moves_or_inserts_what_changed()
    {
        var accept = new RecordingDialogs(confirm: true); var (vm, data) = Make(accept);
        try
        {
            var links = RealData.ImportAll().Where(x => !x.node.Link.Contains('\n') && x.node.Link.Length > 0).Select(x => x.node.Link).Distinct().Take(12).ToList(); Assert.True(links.Count >= 3);
            Assert.True(await vm.PasteAsync(string.Join("\n", links))); var before = vm.Rows.ToList(); Assert.True(before.Count >= 3);
            var actions = new List<System.Collections.Specialized.NotifyCollectionChangedAction>(); vm.Rows.CollectionChanged += (_, e) => actions.Add(e.Action);
            vm.Rebuild(); Assert.Empty(actions); Assert.Equal(before, vm.Rows.ToList());   // nothing changed: nothing touched, the very same row objects
            vm.SortCmd.Execute("name"); Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, actions); Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Remove, actions);
            Assert.Equal(before.Count, vm.Rows.Count); Assert.All(vm.Rows, r => Assert.Contains(r, before));   // a re-sort reuses every row object
            var target = vm.All[0]; target.IsTarget = true; Assert.Equal("target", target.RowState); Assert.Equal(before.Count, vm.Rows.Count);   // marking the server being connected does not rebuild the table
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }

    [RealDataFact]
    public async Task The_diagnostics_do_not_call_an_unchosen_server_a_problem_when_the_list_has_servers()
    {
        var accept = new RecordingDialogs(confirm: true); var (vm, data) = Make(accept);
        try
        {
            var links = RealData.ImportAll().Where(x => !x.node.Link.Contains('\n') && x.node.Link.Length > 0).GroupBy(x => x.node.Scheme).Select(g => g.First().node.Link).ToList();
            Assert.True(await vm.PasteAsync(string.Join("\n", links))); vm.SyncFromLibrary(); Assert.Null(vm.Selected);
            vm.RunDiagCmd.Execute(null); for (int i = 0; i < 200 && (vm.DiagRunning || vm.DiagSteps.Count == 0 || vm.DiagSteps.Any(x => x.Status == "running")); i++) await Task.Delay(100);
            var step = vm.DiagSteps.First(x => x.Name == "Выбранный сервер"); Assert.Equal("ok", step.Status); Assert.Contains("подключится", step.Detail);
            Assert.DoesNotContain(vm.DiagSteps, x => x.Name.Contains("—"));   // no «Родное ядро · —»
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }

    [Fact]
    public void The_settings_file_a_real_Dev_8_wrote_keeps_its_grouping_and_is_never_written_in_the_old_form_again()
    {
        var real = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "corpus", "settings.dev8.real.json")); Assert.Contains("\"GroupMode\"", real);
        var cfg = System.Text.Json.JsonSerializer.Deserialize<Settings>(real)!; Assert.Equal("source", cfg.GroupBy); Assert.True(cfg.GroupSmart); Assert.Equal("ping", cfg.SortBy);   // the old «by subscription» became the level list
        var written = System.Text.Json.JsonSerializer.Serialize(cfg); Assert.DoesNotContain("GroupMode", written); Assert.DoesNotContain("TileState", written); Assert.Contains("\"GroupBy\":\"source\"", written);
        Assert.Equal("source", System.Text.Json.JsonSerializer.Deserialize<Settings>(written)!.GroupBy);
    }

    [RealDataFact]
    public async Task The_levels_the_user_picks_make_nested_header_rows_and_the_filters_narrow_the_list()
    {
        var accept = new RecordingDialogs(confirm: true); var (vm, data) = Make(accept);
        try
        {
            var links = RealData.ImportAll().Where(x => !x.node.Link.Contains('\n') && x.node.Link.Length > 0).Select(x => x.node.Link).Distinct().Take(12).ToList();
            Assert.True(await vm.PasteAsync(string.Join("\n", links))); var total = vm.All.Count; Assert.True(total >= 3);
            vm.Cfg.GroupBy = ""; Assert.DoesNotContain(vm.Rows, r => r.IsHeader); Assert.Equal(total, vm.Rows.Count(r => !r.IsHeader));
            vm.Cfg.GroupSmart = false; vm.Cfg.GroupBy = "type+country";
            var headers = vm.Rows.Where(r => r.IsHeader).ToList(); Assert.Contains(headers, h => h.Depth == 0); Assert.Contains(headers, h => h.Depth == 1);
            Assert.Equal(vm.All.Select(x => x.Proto).Distinct().Count(), headers.Count(h => h.Depth == 0)); Assert.Equal(total, vm.Rows.Count(r => !r.IsHeader));
            Assert.All(vm.Rows.Where(r => !r.IsHeader), r => Assert.Equal(2, r.Depth));
            Assert.All(headers.Where(h => h.Depth == 1), h => Assert.True(h.Title.Length > 2 && h.Title != h.Title.ToLowerInvariant(), "a country header shows the name («Россия»), not the code: " + h.Title));
            var countryHeader = headers.First(h => h.Depth == 1); countryHeader.ToggleCmd!.Execute(null); Assert.True(vm.Rows.Count(r => !r.IsHeader) < total);   // a collapsed group keeps only its header
            vm.ExpandAllCmd.Execute(null); Assert.Equal(total, vm.Rows.Count(r => !r.IsHeader));
            var country = vm.All.First().Country; vm.Cfg.GroupBy = ""; vm.CountryFilter = country; Assert.True(vm.HasFilter); Assert.All(vm.Rows.Where(r => !r.IsHeader), r => Assert.Equal(country, r.Server!.Country));
            vm.ClearFiltersCmd.Execute(null); Assert.False(vm.HasFilter); Assert.Equal(total, vm.Rows.Count(r => !r.IsHeader));
            vm.SortCmd.Execute("name"); vm.SortCmd.Execute("name"); Assert.Equal("name-", vm.Cfg.SortBy.Split(',')[0]); Assert.Equal("▼", vm.MarkName);
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }

    [RealDataFact]
    public async Task The_folder_view_opens_group_after_group_and_the_crumbs_lead_back()
    {
        var accept = new RecordingDialogs(confirm: true); var (vm, data) = Make(accept);
        try
        {
            var links = RealData.ImportAll().Where(x => !x.node.Link.Contains('\n') && x.node.Link.Length > 0).Select(x => x.node.Link).Distinct().Take(12).ToList();
            Assert.True(await vm.PasteAsync(string.Join("\n", links))); var total = vm.All.Count; Assert.True(total >= 3);
            vm.Cfg.GroupSmart = false; vm.Cfg.GroupBy = "country+type"; vm.Cfg.ListMode = "pages";
            Assert.True(vm.HasCards); Assert.Empty(vm.Rows); Assert.Single(vm.Crumbs); Assert.Equal(vm.All.Select(x => x.Country).Distinct().Count(), vm.Cards.Count); Assert.Equal(total, vm.Cards.Sum(c => c.Count));
            Assert.All(vm.Cards, c => { Assert.True(c.HasFlag); Assert.NotEqual(c.FlagCode.ToLowerInvariant(), c.Title.ToLowerInvariant()); });   // a country card: the flag and the NAME
            Assert.DoesNotContain(vm.Rows, r => r.IsHeader);   // no «Подключено» pin in folders
            var first = vm.Cards[0]; vm.OpenGroupCmd.Execute(first); Assert.Equal(2, vm.Crumbs.Count); Assert.Equal(first.Title, vm.Crumbs[1].Title); Assert.True(vm.Crumbs[1].IsLast);
            Assert.True(vm.HasCards); Assert.Equal(first.Count, vm.Cards.Sum(c => c.Count));   // the protocol folders of that country
            vm.OpenGroupCmd.Execute(vm.Cards[0]); Assert.False(vm.HasCards); Assert.NotEmpty(vm.Rows); Assert.All(vm.Rows, r => Assert.False(r.IsHeader)); Assert.Equal(3, vm.Crumbs.Count);   // the last folder holds the servers
            // Esc / the back button: GoUp closes the innermost open folder, the open folders are remembered in the settings, and the toolbar switch is the same setting as the list mode
            Assert.True(vm.InFolder); Assert.Equal(2, vm.Cfg.OpenFolder.Split('\n').Length); Assert.True(vm.GoUp()); Assert.Equal(2, vm.Crumbs.Count); Assert.Single(vm.Cfg.OpenFolder.Split('\n'));
            var restored = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(vm.Cfg))!; Assert.Equal(vm.Cfg.OpenFolder, restored.OpenFolder);
            Assert.True(vm.GoUp()); Assert.False(vm.InFolder); Assert.False(vm.GoUp()); Assert.Equal("", vm.Cfg.OpenFolder);
            vm.Cfg.FoldersOn = false; Assert.Equal("tree", vm.Cfg.ListMode); vm.Cfg.FoldersOn = true; Assert.Equal("pages", vm.Cfg.ListMode); Assert.True(vm.HasCards);
            vm.OpenGroupCmd.Execute(vm.Cards[0]); vm.OpenGroupCmd.Execute(vm.Cards[0]);
            vm.GoCrumbCmd.Execute(vm.Crumbs[1]); Assert.Equal(2, vm.Crumbs.Count); Assert.True(vm.HasCards); vm.UpCmd.Execute(null); Assert.Single(vm.Crumbs); Assert.Equal(total, vm.Cards.Sum(c => c.Count));
            vm.CountryFilter = vm.All[0].Country; Assert.True(vm.HasChips); Assert.Single(vm.Chips); Assert.Single(vm.Cards); vm.Chips[0].Clear.Execute(null); Assert.False(vm.HasChips); Assert.Equal(total, vm.Cards.Sum(c => c.Count));
            vm.Cfg.ListMode = "tree"; Assert.False(vm.HasCards); Assert.Equal(total, vm.Rows.Count(r => !r.IsHeader));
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
            dialogs.Answer = true; Assert.True(await vm.PasteAsync(RealData.ImportAll().First(x => x.node.Scheme == "vless" && !x.node.Link.Contains('\n')).node.Link)); await vm.ShowServerDetails(vm.All.First()); Assert.Contains(dialogs.Asked, a => a.Vm is ServerPageVM);   // the server page is a full-window page now (Edit with a ServerPageVM), not the old details window
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }
}

/// The freeze the owner saw: a core that fails in a loop speaks hundreds of lines a second, and every line rebuilt the whole list of the Logs page. The lines here are the shape of the real ones from the owner's journal (naive connection lines);
/// the view model runs on one "window thread" like in the app, and the test shows logging stays fast, the list keeps its window and ends on the newest line.
[Xunit.Collection("KVN_SHOT_DATA")]   // the data folder variable is process-wide: one after another, never in parallel
public class LogFloodTests
{
    [Fact]
    public void Twenty_thousand_lines_in_a_burst_are_logged_fast_and_the_list_keeps_300_ending_on_the_newest()
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-flood-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data);
        var queue = new System.Collections.Concurrent.BlockingCollection<Action>(); var ui = new Thread(() => { foreach (var a in queue.GetConsumingEnumerable()) a(); }) { IsBackground = true }; ui.Start();
        void Run(Action a) { using var done = new ManualResetEventSlim(); Exception? error = null; queue.Add(() => { try { a(); } catch (Exception e) { error = e; } finally { done.Set(); } }); Assert.True(done.Wait(TimeSpan.FromSeconds(60)), "the window thread did not answer"); if (error != null) throw error; }
        try
        {
            MainVM vm = null!; Run(() => vm = new MainVM(a => { try { queue.Add(a); } catch (InvalidOperationException) { } }, persist: false));   // work posted after the end of the test is nobody's: an exception on a timer thread took the whole run down (2026-12-27)
            long ms = 0; Run(() => { var sw = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 20000; i++) vm.Log("INFO", "naive", $"[1129/000413.{i % 1000:000}:INFO:net\\tools\\naive\\naive_proxy.cc:288] Connection {i} closed: ERR_SOCKS_CONNECTION_FAILED"); ms = sw.ElapsedMilliseconds; });
            // the flushes of the timer run on the window thread after the burst: waited for, not guessed (a loaded host needed more than the 0.9 s that stood here)
            int count = 0; string last = ""; for (int i = 0; i < 600 && !(count == 300 && last.Contains("Connection 19999 ")); i++) { Thread.Sleep(100); Run(() => { count = vm.LogVisible.Count; last = count == 0 ? "" : vm.LogVisible[^1].Text; }); }
            Assert.True(ms < 1500, $"20000 log calls took {ms} ms on the window thread");
            Assert.Equal(300, count); Assert.Contains("Connection 19999 ", last);
            Run(() => vm.Shutdown());
        }
        finally { queue.CompleteAdding(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }
}

/// Owner 2026-12-01: "if a subscription is collapsed, that needs to be remembered instead of expanding it". On the real nodes of the test subscription, grouped by protocol.
[Xunit.Collection("KVN_SHOT_DATA")]   // these tests set the same process-wide variable for the data folder: one after another, never in parallel
public class CollapsedGroupsTests
{
    [RealDataFact]
    public async Task A_collapsed_group_stays_collapsed_when_the_list_is_rebuilt_and_its_path_goes_to_the_settings()
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-collapse-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data);
        var vm = new MainVM(a => a(), persist: false);
        try
        {
            var links = RealData.ImportAll().Where(x => !x.node.Link.Contains('\n') && x.node.Link.Length > 0).GroupBy(x => x.node.Scheme).Select(g => g.First().node.Link).ToList(); Assert.True(links.Count >= 2);
            vm.Dialogs = new AcceptAll(); Assert.True(await vm.PasteAsync(string.Join("\n", links))); vm.Cfg.GroupBy = "type";
            var headers = vm.Rows.Where(r => r.IsHeader).ToList(); Assert.True(headers.Count >= 2, "grouped by protocol there is a header per protocol");
            var first = headers[0]; Assert.True(first.Expanded); int before = vm.Rows.Count; first.ToggleCmd!.Execute(null);
            Assert.True(vm.Rows.Count < before, "the servers of the group are hidden"); Assert.Single(vm.Cfg.CollapsedGroups); Assert.False(vm.Rows.First(r => r.IsHeader && r.Title == first.Title).Expanded);
            // a rebuild (a refresh, a new server, a changed sort) must not open it again
            vm.Cfg.SortBy = "name"; vm.Cfg.SortBy = "name-"; Assert.False(vm.Rows.First(r => r.IsHeader && r.Title == first.Title).Expanded, "still collapsed after a rebuild");
            // the settings carry it through a restart
            var json = System.Text.Json.JsonSerializer.Serialize(vm.Cfg); var again = System.Text.Json.JsonSerializer.Deserialize<Kvn.Core.Settings>(json)!; Assert.Equal(vm.Cfg.CollapsedGroups, again.CollapsedGroups);
            vm.ExpandAllCmd.Execute(null); Assert.Empty(vm.Cfg.CollapsedGroups); Assert.All(vm.Rows.Where(r => r.IsHeader), r => Assert.True(r.Expanded));
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }
    sealed class AcceptAll : IDialogs
    {
        public Task<bool> Confirm(string title, string text, string ok) => Task.FromResult(true);
        public Task<bool> Edit(string title, object vm, string ok) => Task.FromResult(true);
        public Task Details(DetailsVM vm) => Task.CompletedTask;
    }
}

/// Owner 2026-12-01: "show the ping right away … each one on its own line right when it finishes checking", "fix it architecturally". A server the policy turns down answers in its own row the moment the check is asked for (nothing is queued, nothing waits for the pause).
[Xunit.Collection("KVN_SHOT_DATA")]   // these tests set the same process-wide variable for the data folder: one after another, never in parallel
public class PingVerdictTests
{
    sealed class AcceptAll : IDialogs
    {
        public Task<bool> Confirm(string title, string text, string ok) => Task.FromResult(true);
        public Task<bool> Edit(string title, object vm, string ok) => Task.FromResult(true);
        public Task Details(DetailsVM vm) => Task.CompletedTask;
    }
    [RealDataFact]
    public async Task A_real_Hysteria2_server_checked_with_a_tunnel_up_says_why_in_its_row_at_once_and_is_not_queued()
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-verdict-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data);
        var vm = new MainVM(a => a(), persist: false) { Dialogs = new AcceptAll() };
        try
        {
            var link = RealData.ImportAll().First(x => x.node.Scheme is "hysteria2" or "hy2" && !x.node.Link.Contains('\n')).node.Link; Assert.True(await vm.PasteAsync(link));
            var row = vm.All.First(x => x.Proto.StartsWith("Hysteria", StringComparison.OrdinalIgnoreCase)); Assert.Equal("", row.PingText);   // never measured: the cell stays empty
            vm.TunnelProbes = () => true;                                                                                                          // a tunnel is up and the person checks the others from inside it
            await vm.PingOneAsync(row);
            Assert.Equal("н/д", row.PingText); Assert.False(row.PingBusy, "a server turned down is not «checking»"); Assert.Contains("через туннель", row.PingWords); Assert.Equal(1, row.AddressSpan);   // the address must not run over the cell that now says something
            Assert.Contains(vm.Toasts.Items, t => t.Message.Contains(row.Name) && t.Message.Contains("н/д"));
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }
}

/// The owner's PC reported `ArgumentException` in `MainVM.AddRecent` (called from `FlushLogs`) for versions 0.9.0.34, .35 and .36: the list shown on the dashboard was changed from a nested notification and from other threads. Now it is changed in one place, on the window thread.
[Xunit.Collection("KVN_SHOT_DATA")]
public class RecentEventsTests
{
    [Fact]
    public async Task Lines_logged_from_many_threads_at_once_end_up_as_the_newest_five_and_never_throw()
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-recent-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data);
        var vm = new MainVM(a => a(), persist: false);
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() => { for (int i = 0; i < 200; i++) vm.Log("INFO", "core", $"поток {t}, строка {i}"); })));
            vm.FlushLogsNow(); Assert.InRange(vm.Recent.Count, 1, 5); Assert.False(vm.NoRecent);
            vm.Log("INFO", "core", "самая новая"); vm.FlushLogsNow(); Assert.Equal("самая новая", vm.Recent[0].Text); Assert.True(vm.Recent.Count <= 5);
            Assert.Equal(vm.Recent.Count, vm.Recent.Select(l => l).Distinct().Count());   // no line twice
        }
        finally { vm.Shutdown(); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); try { Directory.Delete(data, true); } catch (IOException) { } }
    }
}

/// A saved service pin at start (field crash 0.9.2-0.9.9, 2026-12-03: «System.ArgumentNullException (Parameter 'source') at ServicesVM.NameOf ← Refresh ← MainVM..ctor», the app closed at every start; the pin came with the old app's settings):
/// the main window builds the Services page BEFORE its server list exists, so the page must name a pinned server without the list and name it properly once the list is there.
public class ServicesPinAtStartTests
{
    [Fact]
    public async Task A_saved_pin_does_not_crash_the_page_built_before_the_server_list_and_the_name_appears_once_the_list_is_there()
    {
        var d = Path.Combine(Path.GetTempPath(), "kvn-pin-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(d); var paths = new Kvn.Services.AppPaths(d, Path.Combine(d, "data"));
        try
        {
            await using var conn = new Kvn.Services.ConnectionService(paths) { ApplySystemProxy = false };
            var slots = new Kvn.Services.SlotController(conn, new Kvn.Services.RoutingConfig(paths), () => Array.Empty<Kvn.Services.SlotCandidate>(), _ => { });
            var pins = new Dictionary<string, string> { ["youtube"] = "node-1" }; List<ServerItem>? list = null;   // MainVM: `() => All` while All is still null
            var page = new ServicesVM(slots, conn, () => null, () => list!, () => pins, p => pins = p, _ => { }, (_, _, _) => { }, a => a(), () => Task.CompletedTask);
            var row = page.Rows.Single(r => r.Id == "youtube"); Assert.True(row.Pinned); Assert.Equal("Закреплён: node-1", row.ServerText);
            list = new List<ServerItem> { new() { StoredId = "node-1", Name = "Сервер из подписки" } }; page.Refresh();
            Assert.Equal("Закреплён: Сервер из подписки", row.ServerText);
        }
        finally { try { Directory.Delete(d, true); } catch (IOException) { } }
    }
}
