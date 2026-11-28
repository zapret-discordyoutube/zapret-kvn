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
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            if (AboutUsData.Icons.TryGetValue(link.Icon, out var icon))
            {
                var mark = new PathIcon { Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), icon.Path), Width = 18, Height = 18 };
                if (primary) mark.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
                else if (icon.Brand is { } brand) mark.Foreground = new SolidColorBrush(Hex(brand));
                content.Children.Add(mark);
            }
            content.Children.Add(new TextBlock { Text = link.Title, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = content, Width = 290, Padding = new Thickness(14, 8, 14, 8), HorizontalContentAlignment = HorizontalAlignment.Left };
            if (primary && Application.Current.Resources.TryGetValue("PrimaryButton", out var style) && style is Style s) button.Style = s;
            var url = link.Url; button.Click += async (_, _) => { try { await Windows.System.Launcher.LaunchUriAsync(new Uri(url)); } catch (Exception) { } };
            row.Children.Add(button);
            row.Children.Add(new TextBlock { Text = link.Subtitle, Style = (Style)Application.Current.Resources["Muted"], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) });
            host.Children.Add(row);
        }
    }
    static Windows.UI.Color Hex(string rgb) => Windows.UI.Color.FromArgb(255, Convert.ToByte(rgb[1..3], 16), Convert.ToByte(rgb[3..5], 16), Convert.ToByte(rgb[5..7], 16));
}
#endif
