using Kvn.Core;
using Xunit;
namespace Kvn.Tests;

/// The shortcut table. The set is checked against v2rayN's own handler (`ProfilesView.xaml.cs`, read from its source on 2026-12-01): the keys it uses for the same actions are the keys here.
public class HotkeysTests
{
    [Fact]
    public void No_two_shortcuts_share_a_key_and_every_one_has_words_and_a_readable_text()
    {
        Assert.Equal(Hotkeys.All.Count, Hotkeys.All.Select(h => (h.Key, h.Ctrl)).Distinct().Count()); Assert.Equal(Hotkeys.All.Count, Hotkeys.All.Select(h => h.Id).Distinct().Count());
        Assert.All(Hotkeys.All, h => { Assert.False(string.IsNullOrWhiteSpace(h.Title)); Assert.Matches(@"^(Ctrl\+)?([A-Z]|Enter|Del|Esc)$", h.Text); });
    }

    [Theory]
    [InlineData("Enter", false, "connect"), InlineData("R", true, "ping"), InlineData("T", true, "speed"), InlineData("E", true, "find"), InlineData("D", true, "details"),
     InlineData("Delete", false, "delete"), InlineData("C", true, "copy"), InlineData("Escape", false, "stop")]
    public void The_list_keeps_the_keys_of_v2rayN_for_the_same_actions(string key, bool ctrl, string id) => Assert.Equal(id, Hotkeys.Find(Hotkeys.List, key, ctrl)?.Id);

    [Fact]
    public void A_plain_letter_never_triggers_anything_so_typing_in_the_list_is_safe_and_the_text_matches_the_key()
    {
        foreach (var letter in "ABCDEFGHIJKLMNOPQRSTUVWXYZ") Assert.Null(Hotkeys.Find(Hotkeys.All, letter.ToString(), ctrl: false));
        Assert.Equal("Ctrl+R", Hotkeys.Ping.Text); Assert.Equal("Del", Hotkeys.Delete.Text); Assert.Equal("Esc", Hotkeys.Stop.Text); Assert.Equal("Проверить задержку (Ctrl+R)", Hotkeys.Tip("Проверить задержку", Hotkeys.Ping));
    }
}
