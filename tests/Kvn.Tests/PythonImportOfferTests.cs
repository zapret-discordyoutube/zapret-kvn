using System.Text.Json;
using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The offer to bring the old app's data over is a banner that stays until the person imports or dismisses it (a one-time toast was missed and nobody ever got the servers imported; found in the bridge's real run, 2026-12-02).
[Xunit.Collection("KVN_SHOT_DATA")]   // builds a MainVM: process-wide data folder variable and the last-built-view-model static
public class PythonImportOfferTests
{
    [Fact]
    public void The_banner_is_off_by_default_and_dismissing_it_is_remembered_in_the_settings_file()
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-offer-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data);
        try
        {
            var vm = new MainVM(a => a(), persist: false);
            Assert.False(vm.PythonImportOffer); Assert.False(vm.Cfg.PythonImportDismissed);
            var raised = new List<string>(); vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");
            vm.ShowPythonImportBannerForRender(); Assert.True(vm.PythonImportOffer); Assert.Contains(nameof(MainVM.PythonImportOffer), raised);
            vm.DismissPythonImportCmd.Execute(null); Assert.False(vm.PythonImportOffer); Assert.True(vm.Cfg.PythonImportDismissed);
            // the flag survives the settings file; a file written by 0.9.1 (with the old toast flag) is still read
            var json = JsonSerializer.Serialize(vm.Cfg); Assert.Contains("\"PythonImportDismissed\":true", json);
            var back = JsonSerializer.Deserialize<Settings>(json.Replace("\"TourDone\"", "\"PythonImportAsked\":true,\"TourDone\""))!; Assert.True(back.PythonImportDismissed);
        }
        finally { Environment.SetEnvironmentVariable("KVN_SHOT_DATA", null); }
    }

    [Fact]
    public void A_settings_file_of_the_bridge_with_only_the_autostart_still_offers_the_import()
    {
        var first = JsonSerializer.Deserialize<Settings>("{\"LaunchOnStartup\": true}")!;   // exactly what the bridge writes for a person whose Python autostart was on
        Assert.True(first.LaunchOnStartup); Assert.False(first.PythonImportDismissed); Assert.False(first.TourDone);
    }
}
