#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Pages;
/// «О нас»: the links come from `AboutUsData` (generated from the Python page), the icons are the brand paths of 24x24 drawn as PathIcon in the colour of the brand, or in the colour of the text for a mark that follows the theme.
public partial class AboutUsPage : UserControl, IPage
{
    public AboutUsPage()
    {
        InitializeComponent();
        Fill(BotHost, new[] { AboutUsData.Bot }, primary: true); Fill(ChannelsHost, AboutUsData.Channels, false); Fill(ResourcesHost, AboutUsData.Resources, false);
    }
    public void Attach(MainVM vm) { }

    static void Fill(StackPanel host, IEnumerable<AboutLink> links, bool primary)
    {
        foreach (var link in links)
        {
            // a full-width card: icon tile, title with its description under it, an "open" arrow on the right
            var grid = new Grid { ColumnSpacing = 16 }; grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tile = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(primary ? Windows.UI.Color.FromArgb(60, 255, 255, 255) : Windows.UI.Color.FromArgb(34, 128, 128, 128)), VerticalAlignment = VerticalAlignment.Center };
            if (AboutUsData.Icons.TryGetValue(link.Icon, out var icon))
            {
                // the brand paths are drawn on a 24x24 canvas: keep that canvas (a viewbox scales it as a whole), so a mark is never cropped or squeezed to its own bounding box
                Windows.UI.Color color = primary ? Microsoft.UI.Colors.White : icon.Brand is { } brand ? Hex(brand) : Windows.UI.Color.FromArgb(255, 200, 200, 200);
                var path = new Microsoft.UI.Xaml.Shapes.Path { Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), icon.Path), Width = 24, Height = 24, Stretch = Stretch.None, Fill = icon.Brand is null && !primary ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] : new SolidColorBrush(color) };
                tile.Child = new Viewbox { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = new Canvas { Width = 24, Height = 24, Children = { path } } };
            }
            grid.Children.Add(tile);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 }; Grid.SetColumn(texts, 1);
            texts.Children.Add(new TextBlock { Text = link.Title, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            texts.Children.Add(new TextBlock { Text = link.Subtitle, FontSize = 12, Opacity = primary ? 0.85 : 0.65, TextWrapping = TextWrapping.Wrap });
            grid.Children.Add(texts);
            var arrow = new FontIcon { Glyph = "\uE8A7", FontSize = 14, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(arrow, 2); grid.Children.Add(arrow);
            var button = new Button { Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(16, 12, 18, 12), MinHeight = 68, Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(10) };
            if (primary && Application.Current.Resources.TryGetValue("PrimaryButton", out var style) && style is Style s) button.Style = s;
            Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(button, link.Url);
            var url = link.Url; button.Click += async (_, _) => { try { await Windows.System.Launcher.LaunchUriAsync(new Uri(url)); } catch (Exception) { } };
            host.Children.Add(button);
        }
    }
    static Windows.UI.Color Hex(string rgb) => Windows.UI.Color.FromArgb(255, Convert.ToByte(rgb[1..3], 16), Convert.ToByte(rgb[3..5], 16), Convert.ToByte(rgb[5..7], 16));
}
#endif
