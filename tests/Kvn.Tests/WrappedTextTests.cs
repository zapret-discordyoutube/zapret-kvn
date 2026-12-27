using System.Xml.Linq;
using Xunit;
namespace Kvn.Tests;

/// A horizontal StackPanel measures its children with endless width: a text that should wrap in it never does, or wraps at its own MaxWidth, and what does not fit is cut at the edge without a sign. The line of text of the service lost its middle that way on the
/// card of a subscription («…@zapretvpns_bot и … работает?», 2026-12-27). Such a text belongs into a Grid with a star column.
public class WrappedTextTests
{
    static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "src")) && Directory.Exists(Path.Combine(d.FullName, "tests"))) return d.FullName;
        throw new DirectoryNotFoundException("the source tree is not above the test output");
    }

    internal static List<string> Cut(string file, XElement root)
    {
        var bad = new List<string>();
        void Walk(XElement e, bool endless)
        {
            var name = e.Name.LocalName; string? A(string n) => e.Attribute(n)?.Value;
            if (name == "TextBlock") { if (endless && A("TextWrapping") == "Wrap" && A("Width") is null) bad.Add($"{file}: {A("Text")}"); return; }
            if (A("Width") is not null || A("MaxWidth") is not null) endless = false;
            else if (name == "StackPanel") endless |= A("Orientation") == "Horizontal";
            else if (name != "Border") endless = false;
            foreach (var c in e.Elements()) Walk(c, endless);
        }
        Walk(root, false); return bad;
    }

    [Fact]
    public void No_wrapping_text_stands_in_a_row_that_gives_it_endless_width()
    {
        var pages = Directory.GetFiles(Path.Combine(Root(), "app", "winui", "Gen"), "*.xaml", SearchOption.AllDirectories).Append(Path.Combine(Root(), "app", "winui", "MainWindow.xaml")).ToList(); Assert.True(pages.Count > 20);
        var bad = pages.SelectMany(p => Cut(Path.GetFileName(p), XDocument.Load(p).Root!)).ToList(); Assert.True(bad.Count == 0, "put the text into a Grid with a star column: " + string.Join(" | ", bad));
        // the row that was cut
        Assert.Single(Cut("card", XElement.Parse("<Border><StackPanel Orientation=\"Horizontal\"><FontIcon/><TextBlock Text=\"x\" TextWrapping=\"Wrap\" MaxWidth=\"560\"/></StackPanel></Border>")));
    }
}
