using System.Text.RegularExpressions;
using Xunit;
namespace Kvn.Tests;

/// A spinner that is only hidden goes on turning: the compositor of the window then draws at the rate of the monitor for nothing (9 % of a core at 170 Hz on the owner's PC, 2026-12-22), and takes a whole core while the monitor is switched off.
/// So a ring or a bar without an end says when it works, never «always», and an endless storyboard names the element it is seen on (Anim.Run, on:).
public class EndlessAnimationTests
{
    static string App() { DirectoryInfo? d = new(AppContext.BaseDirectory); while (d is not null && !(Directory.Exists(Path.Combine(d.FullName, "src")) && Directory.Exists(Path.Combine(d.FullName, "tests")))) d = d.Parent; Assert.NotNull(d); return Path.Combine(d!.FullName, "app"); }
    static IEnumerable<string> Files(string app, params string[] ends) { char s = Path.DirectorySeparatorChar; return Directory.EnumerateFiles(app, "*", SearchOption.AllDirectories).Where(f => !f.Contains($"{s}obj{s}") && !f.Contains($"{s}bin{s}") && ends.Any(f.EndsWith)); }

    [Fact]
    public void No_ring_or_bar_turns_all_the_time()
    {
        int seen = 0; var bad = new List<string>();
        foreach (var file in Files(App(), ".xaml", ".tpl")) { seen++; if (Regex.IsMatch(File.ReadAllText(file), "(IsActive|IsIndeterminate)=\"True\"")) bad.Add(Path.GetFileName(file)); }
        Assert.True(seen > 40, "the pages of the app were not found"); Assert.True(bad.Count == 0, "bind it to what it waits for: " + string.Join(", ", bad));
    }

    [Fact]
    public void An_endless_storyboard_names_where_it_is_seen()
    {
        int seen = 0; var bad = new List<string>();
        foreach (var file in Files(App(), ".cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"Anim\.Run\((\w+), [^;]*?loop: true[^;]*;")) { seen++; if (!m.Value.Contains(", on: ") && m.Groups[1].Value != "StatusDot") bad.Add(Path.GetFileName(file) + ": " + m.Groups[1].Value); }
        Assert.True(seen >= 5, "the endless animations were not found"); Assert.True(bad.Count == 0, "say on which element: " + string.Join(", ", bad));
    }
}
