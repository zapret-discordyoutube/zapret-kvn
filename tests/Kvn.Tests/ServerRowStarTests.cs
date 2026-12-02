using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The star of a row no longer binds to the page's view-model through the element tree (a binding per row of a big list): the item carries its own command.
[Xunit.Collection("KVN_SHOT_DATA")]   // builds a MainVM: the item commands reach the LAST view-model built in the process, and the data folder variable is process-wide: one after another, never in parallel
public class ServerRowStarTests
{
    [Fact]
    public void The_star_command_of_the_item_itself_toggles_the_favorite_through_the_view_model()
    {
        var data = Path.Combine(Path.GetTempPath(), "kvn-star-" + Guid.NewGuid().ToString("N")[..8]); Environment.SetEnvironmentVariable("KVN_SHOT_DATA", data);
        var vm = new MainVM(a => a(), persist: false);
        var item = new ServerItem { Id = 1, Name = "Hipolyak · VLESS WS · TLS · V22", Country = "pl", Proto = "VLESS WS", Core = "Xray", Address = "h.example" }; vm.All.Add(item);
        Assert.False(item.Favorite); item.ToggleCmd.Execute(null); Assert.True(item.Favorite);   // the same star the button of the row presses
        item.ToggleCmd.Execute(null); Assert.False(item.Favorite); Assert.Same(item.ToggleCmd, item.ToggleCmd);   // made once per item, not per realization
    }
}
