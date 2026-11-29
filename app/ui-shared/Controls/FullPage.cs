#if !WPF
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
namespace Kvn.Ui.Controls;

/// A page that fills the window in place of a dialog (owner 2026-11-28: no pop-up windows). Header: a back arrow, the breadcrumb «Серверы › Подписки › имя» (every crumb but the last goes back) and a «⋯» menu; the body scrolls and is as wide as the window allows;
/// the footer has the main action and «Отмена». Esc goes back. `Done` completes with true when the main action was taken.
public sealed class FullPage : Grid
{
    readonly TaskCompletionSource<bool> _done = new();
    public Task<bool> Done => _done.Task;
    public void Close(bool ok) => _done.TrySetResult(ok);

    public FullPage(IReadOnlyList<string> crumbs, FrameworkElement body, string? primary, string closeText, Func<bool>? onPrimary = null)
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Style? ghost = Application.Current.Resources.TryGetValue("GhostButton", out var g) ? g as Style : null, accent = Application.Current.Resources.TryGetValue("PrimaryButton", out var pb) ? pb as Style : null;

        var header = new Grid { Margin = new Thickness(20, 12, 24, 6), ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Style = ghost, MinWidth = 36, MinHeight = 36, Padding = new Thickness(0) }; ToolTipService.SetToolTip(back, "Назад (Esc)"); back.Click += (_, _) => Close(false);
        header.Children.Add(back);
        var trail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(trail, 1);
        for (int i = 0; i < crumbs.Count; i++)
        {
            bool last = i == crumbs.Count - 1;
            var tb = new TextBlock { Text = crumbs[i], FontSize = last ? 22 : 15, FontWeight = last ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal, Opacity = last ? 1 : 0.6, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            if (!last) { tb.Tapped += (_, _) => Close(false); tb.PointerEntered += (_, _) => tb.Opacity = 1; tb.PointerExited += (_, _) => tb.Opacity = 0.6; }
            trail.Children.Add(tb);
            if (!last) trail.Children.Add(new FontIcon { Glyph = "", FontSize = 10, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center });
        }
        header.Children.Add(trail);
        // no «⋯» menu and no stretched bar at the bottom (owner 2026-11-29): a form carries its own buttons right under the fields; a wide page (a table, an editor) has compact buttons here, at the right of the header
        bool wide = body.Tag as string == "wide" || (body as UserControl)?.Content is FrameworkElement { Tag: "wide" };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(actions, 2);
        Button MakeOk() { var ok = new Button { Content = primary, Style = accent, Padding = new Thickness(22, 7, 22, 7), MinWidth = 150 }; ok.Click += (_, _) => { if (onPrimary is null || onPrimary()) Close(true); }; return ok; }
        Button MakeCancel() { var cancel = new Button { Content = closeText, Padding = new Thickness(20, 7, 20, 7), MinWidth = 100 }; cancel.Click += (_, _) => Close(false); return cancel; }
        if (wide) { if (primary is not null) actions.Children.Add(MakeOk()); actions.Children.Add(MakeCancel()); }
        header.Children.Add(actions); Children.Add(header);

        if (wide)
        {
            // a table or an editor: the whole width and height of the window; the body scrolls itself (a list virtualizes, an editor has its own scroll bars)
            body.Margin = new Thickness(40, 8, 40, 14); Grid.SetRow(body, 1); Grid.SetRowSpan(body, 2); Children.Add(body);
        }
        else
        {
            // a form: one centred column, the fields, and the buttons right under them (left-aligned, normal size)
            var column = new StackPanel { MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 22, Margin = new Thickness(32, 14, 32, 40) };
            body.HorizontalAlignment = HorizontalAlignment.Stretch; column.Children.Add(body);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            if (primary is not null) buttons.Children.Add(MakeOk()); buttons.Children.Add(MakeCancel()); column.Children.Add(buttons);
            var scroll = new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch }; Grid.SetRow(scroll, 1); Grid.SetRowSpan(scroll, 2); Children.Add(scroll);
        }

        KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Close(false); } };
        Loaded += (_, _) => Focus(FocusState.Pointer);   // Esc works from here; a keyboard-style focus would draw a box round the first button (the back arrow)
    }
}
#endif
