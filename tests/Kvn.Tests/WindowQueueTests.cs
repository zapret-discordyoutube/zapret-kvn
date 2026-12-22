using System.Text.RegularExpressions;
using Xunit;
namespace Kvn.Tests;

/// An exception that leaves a raw callback of the window's queue ends the process natively (0xC000027B in CoreMessagingXP.dll), past every handler and report (measured on win10, 2026-12-22). The one safe door is
/// app/ui-shared/UiQueue.cs; this test keeps raw calls out of the rest of the program.
public class WindowQueueTests
{
    [Fact]
    public void No_raw_call_of_the_window_queue_in_the_app()
    {
        DirectoryInfo? d = new(AppContext.BaseDirectory); while (d is not null && !(Directory.Exists(Path.Combine(d.FullName, "src")) && Directory.Exists(Path.Combine(d.FullName, "tests")))) d = d.Parent;
        Assert.NotNull(d); var app = Path.Combine(d!.FullName, "app"); int seen = 0; var bad = new List<string>(); char sep = Path.DirectorySeparatorChar;
        foreach (var file in Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{sep}obj{sep}") || file.Contains($"{sep}bin{sep}")) continue; seen++;
            if (Path.GetFileName(file) == "UiQueue.cs") continue;
            var lines = File.ReadAllLines(file); for (int i = 0; i < lines.Length; i++) if (Regex.IsMatch(lines[i], @"\.TryEnqueue\(|\.CreateTimer\(")) bad.Add($"{Path.GetFileName(file)}:{i + 1}");
        }
        Assert.True(seen > 50, "the sources of the app were not found"); Assert.True(bad.Count == 0, "use UiQueue.Post / UiQueue.Timer: " + string.Join(", ", bad));
    }
}
