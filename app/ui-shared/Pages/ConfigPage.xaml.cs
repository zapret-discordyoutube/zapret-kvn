#if !WPF
using Kvn.Core;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Pages;
public partial class ConfigPage : UserControl, IPage
{
    public ConfigPage() { InitializeComponent(); Editor.SchemaFile = System.IO.Path.Combine(AppContext.BaseDirectory, "schema", "singbox-schema.json"); }
    public void Attach(MainVM vm) { Editor.SaveRequested += () => vm.Routing.SaveTextCmd.Execute(null); }
}
#endif
