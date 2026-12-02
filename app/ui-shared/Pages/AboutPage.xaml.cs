#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
namespace Kvn.Ui.Pages;

/// «О проекте»: the logo of the app; a click on the shield turns it once around.
public partial class AboutPage : UserControl, IPage
{
    public AboutPage()
    {
        InitializeComponent();
        try { AboutLogo.Source = new BitmapImage(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "logo-256.png"))); } catch (Exception) { }
        AboutLogo.Tapped += (_, _) => Anim.Spin(AboutLogo);
    }
    public void Attach(MainVM vm) { }
}
#endif
