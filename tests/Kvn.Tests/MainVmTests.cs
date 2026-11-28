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
