#if WPF
using System.Windows.Controls;
#else
using Microsoft.UI.Xaml.Controls;
#endif
namespace Kvn.Ui.Pages;
public partial class ServicesPage : UserControl
{
    public ServicesPage() { InitializeComponent(); }
    /// The page's own scroller (the screenshot run scrolls it to show the services under the fold).
    public ScrollViewer PageScroll => Scroll;
}
