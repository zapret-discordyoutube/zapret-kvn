#if !WPF
using Kvn.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Controls;

/// Draws release notes: the blocks of `MarkdownLite` as headings, bullets and paragraphs with bold, italic and code spans. Text wraps to the width of the card, and a line can be selected and copied.
public sealed class MarkdownView : StackPanel
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(nameof(Markdown), typeof(string), typeof(MarkdownView), new PropertyMetadata("", (d, e) => ((MarkdownView)d).Rebuild((string)e.NewValue)));
    public string Markdown { get => (string)GetValue(MarkdownProperty); set => SetValue(MarkdownProperty, value); }
    public MarkdownView() { Spacing = 6; }

    void Rebuild(string text)
    {
        Children.Clear(); if (string.IsNullOrWhiteSpace(text)) return; bool first = true;
        foreach (var b in MarkdownLite.Parse(text))
        {
            if (b.Kind == MdKind.Heading && b.Level == 1) continue;   // the title of a release repeats the version the card already shows
            switch (b.Kind)
            {
                case MdKind.Heading:
                    var h = Text(b, b.Level <= 2 ? 15 : 14, FontWeights.SemiBold); h.Margin = new Thickness(0, first ? 0 : 10, 0, 2); Children.Add(h); break;
                case MdKind.Bullet:
                    var row = new Grid { ColumnSpacing = 10 }; row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.Children.Add(new TextBlock { Text = "•", Opacity = 0.7, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top });
                    var t = Text(b, 14, FontWeights.Normal); Grid.SetColumn(t, 1); row.Children.Add(t); Children.Add(row); break;
                default: Children.Add(Text(b, 14, FontWeights.Normal, 0.8)); break;
            }
            first = false;
        }
    }

    static TextBlock Text(MdBlock b, double size, Windows.UI.Text.FontWeight weight, double opacity = 1)
    {
        var tb = new TextBlock { FontSize = size, FontWeight = weight, Opacity = opacity, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, LineHeight = size + 8 };
        foreach (var sp in b.Spans)
        {
            var run = new Run { Text = sp.Text };
            switch (sp.Style) { case MdStyle.Bold: run.FontWeight = FontWeights.SemiBold; break; case MdStyle.Italic: run.FontStyle = Windows.UI.Text.FontStyle.Italic; break; case MdStyle.Code: run.FontFamily = new FontFamily("Cascadia Mono, Consolas"); run.FontSize = size - 1; break; }
            tb.Inlines.Add(run);
        }
        return tb;
    }
}
#endif
