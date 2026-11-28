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
        var more = new Button { Content = new FontIcon { Glyph = "", FontSize = 16 }, Style = ghost, MinWidth = 36, MinHeight = 36, Padding = new Thickness(0) }; Grid.SetColumn(more, 2); ToolTipService.SetToolTip(more, "Ещё");
        var menu = new MenuFlyout();
        if (primary is not null) { var save = new MenuFlyoutItem { Text = primary, Icon = new FontIcon { Glyph = "" } }; save.Click += (_, _) => { if (onPrimary is null || onPrimary()) Close(true); }; menu.Items.Add(save); }
        var closeItem = new MenuFlyoutItem { Text = closeText, Icon = new FontIcon { Glyph = "" } }; closeItem.Click += (_, _) => Close(false); menu.Items.Add(closeItem);
        more.Flyout = menu; header.Children.Add(more); Children.Add(header);

        if (body.Tag as string == "wide" || (body as UserControl)?.Content is FrameworkElement { Tag: "wide" })
        {
            // a table or an editor: the whole width and height of the window; the body scrolls itself (a list virtualizes, an editor has its own scroll bars)
            body.Margin = new Thickness(40, 8, 40, 14); Grid.SetRow(body, 1); Children.Add(body);
        }
        else
        {
            var wrap = new Grid { MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(40, 8, 40, 16) }; wrap.Children.Add(body);
            var scroll = new ScrollViewer { Content = wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }; Grid.SetRow(scroll, 1); Children.Add(scroll);
        }

        var footer = new Grid { Margin = new Thickness(24, 6, 24, 18), ColumnSpacing = 10, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 1000 }; Grid.SetRow(footer, 2);
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = primary is null ? GridLength.Auto : new GridLength(1, GridUnitType.Star) }); footer.ColumnDefinitions.Add(new ColumnDefinition { Width = primary is null ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        if (primary is not null)
        {
            var ok = new Button { Content = primary, Style = accent, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 220, Padding = new Thickness(24, 8, 24, 8) }; ok.Click += (_, _) => { if (onPrimary is null || onPrimary()) Close(true); };
            footer.Children.Add(ok);
        }
        var cancel = new Button { Content = closeText, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 140, Padding = new Thickness(24, 8, 24, 8) }; Grid.SetColumn(cancel, primary is null ? 0 : 1); cancel.Click += (_, _) => Close(false); footer.Children.Add(cancel);
        Children.Add(footer);

        KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Close(false); } };
        Loaded += (_, _) => Focus(FocusState.Programmatic);
    }
}
#endif
