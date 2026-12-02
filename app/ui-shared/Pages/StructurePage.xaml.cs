#if !WPF
using Kvn.Core;
using Kvn.Routing;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Collections.Specialized;
using System.ComponentModel;
namespace Kvn.Ui.Pages;

/// The structured routing page: a section's items on the left, the form of the selected one on the right. The forms are built in code from what the schema says (a recursive template is not possible in XAML): one control per
/// parameter, chosen by `FieldRow.Kind`; every edit is committed through the view-model, which writes into the JSON exactly what the Python app writes.
public partial class StructurePage : UserControl, IPage
{
    MainVM? _vm; StructureVM? _s;
    public StructurePage() { InitializeComponent(); Loaded += (_, _) => _s?.Reload(); }
    public void Attach(MainVM vm)
    {
        _vm = vm; _s = vm.Structure; _s.PropertyChanged += OnChanged; _s.Items.CollectionChanged += (_, _) => EmptyText.Visibility = _s.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AddBtn.Click += (_, _) => ShowAddMenu(AddBtn); _s.Reload(); RenderGeneral(); RenderForm(); RenderFinal();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StructureVM.Form)) { if (_s?.Form is { } f) { f.Rebuilt -= RenderForm; f.Rebuilt += RenderForm; } RenderForm(); }
        else if (e.PropertyName == nameof(StructureVM.FinalForm)) RenderFinal();
        else if (e.PropertyName == nameof(StructureVM.GeneralForms) || e.PropertyName == nameof(StructureVM.Notice)) RenderGeneral();
    }

    void ShowAddMenu(FrameworkElement anchor)
    {
        if (_s is null) return; var menu = new MenuFlyout(); var subs = new Dictionary<string, MenuFlyoutSubItem>();
        foreach (var (label, sub, create) in _s.AddOptions())
        {
            var item = new MenuFlyoutItem { Text = Catalog.EnumLabel("type", label) == label ? label : $"{Catalog.EnumLabel("type", label)}  ·  {label}" }; var make = create; item.Click += (_, _) => _s.Add(make);
            if (sub.Length == 0) menu.Items.Add(item);
            else { if (!subs.TryGetValue(sub, out var holder)) { holder = new MenuFlyoutSubItem { Text = sub }; subs[sub] = holder; menu.Items.Add(holder); } holder.Items.Add(item); }
        }
        menu.ShowAt(anchor);
    }

    /// The choice under the list of rules: where traffic goes when no rule matched.
    void RenderFinal()
    {
        if (_s?.FinalForm is not { } form) { FinalHost.Content = null; return; }
        form.Rebuilt -= RenderFinal; form.Rebuilt += RenderFinal;
        FinalHost.Content = new StackPanel { Spacing = 8, Children = { BuildForm(form), new TextBlock { Text = "Сюда уходит весь трафик, который не подошёл ни под одно правило выше.", Opacity = 0.65, FontSize = 12, TextWrapping = TextWrapping.Wrap } } };
    }

    void RenderForm() { FormHost.Content = _s?.Form is { } form ? BuildForm(form) : null; }

    void RenderGeneral()
    {
        GeneralHost.Items.Clear(); if (_s is null || !_s.IsGeneral) return;
        foreach (var form in _s.GeneralForms)
        {
            form.Rebuilt -= RenderGeneral; form.Rebuilt += RenderGeneral;
            GeneralHost.Items.Add(new Border { Style = (Style)Application.Current.Resources["Card"], Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 0, 12), Child = new StackPanel { Children = { new TextBlock { Text = form.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) }, BuildForm(form) } } });
        }
    }

    /// The whole form of an object: the note of the app, then every group (title, kind, parameters, «add»).
    FrameworkElement BuildForm(FormVM form)
    {
        var panel = new StackPanel { Spacing = 12 };
        if (form.HasNote) panel.Children.Add(new TextBlock { Text = form.Note, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
        if (form.UnknownKind) panel.Children.Add(new TextBlock { Text = "Этот тип ядро не знает — объект показан как JSON. Проверьте тип или исправьте его в JSON.", TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
        foreach (var group in form.Groups)
        {
            if (group.HasTitle) panel.Children.Add(new TextBlock { Text = group.Title, FontWeight = FontWeights.SemiBold });
            var rows = new StackPanel { Spacing = 10 };
            if (group.HasChoice) rows.Children.Add(Labelled(group.ChoiceLabel, ChoiceBox(group), null));
            foreach (var row in group.Rows) rows.Children.Add(BuildRow(row));
            panel.Children.Add(rows);
            if (group.CanAdd) { var add = new Button { Content = group.AddText, Padding = new Thickness(12, 5, 12, 5) }; var g = group; add.Click += (_, _) => ShowFieldMenu(add, g); panel.Children.Add(add); }
        }
        if (form.Unknown.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = "Неизвестные поля", FontWeight = FontWeights.SemiBold });
            foreach (var row in form.Unknown) panel.Children.Add(BuildRow(row, unknown: true));
        }
        return panel;
    }

    static void ShowFieldMenu(FrameworkElement anchor, GroupVM group)
    {
        var menu = new MenuFlyout(); var subs = new Dictionary<string, MenuFlyoutSubItem>();
        foreach (var entry in group.Entries)
        {
            var item = new MenuFlyoutItem { Text = entry.Text }; var e = entry; item.Click += (_, _) => group.Add(e);
            if (entry.Submenu.Length == 0) menu.Items.Add(item);
            else { if (!subs.TryGetValue(entry.Submenu, out var holder)) { holder = new MenuFlyoutSubItem { Text = entry.Submenu }; subs[entry.Submenu] = holder; menu.Items.Add(holder); } holder.Items.Add(item); }
        }
        menu.ShowAt(anchor);
    }

    static ComboBox ChoiceBox(GroupVM group)
    {
        var box = new ComboBox { ItemsSource = group.VariantLabels, SelectedItem = group.Variant, MinWidth = 240, IsEnabled = group.Enabled };
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is string s) group.Variant = s; };
        return box;
    }

    static FrameworkElement Labelled(string label, FrameworkElement control, FrameworkElement? extra)
    {
        var grid = new Grid { ColumnSpacing = 16 }; grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0) }); Grid.SetColumn(control, 1); grid.Children.Add(control);
        return grid;
    }

    /// An object field: its own form, indented under a thin rule, drawn again when its structure changes (the `ObjectEditor` of the Python app).
    FrameworkElement NestedHost(FormVM nested)
    {
        var host = new Border { BorderThickness = new Thickness(2, 0, 0, 0), BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(90, 128, 128, 128)), Padding = new Thickness(12, 2, 0, 2), Child = BuildForm(nested) };
        nested.Rebuilt += () => host.Child = BuildForm(nested); return host;
    }

    /// A «string | object» field: the short form (text or a tag) or the object's form, with the button that switches between them (the `UnionEditor` of the Python app).
    FrameworkElement UnionHost(FieldRow row)
    {
        var holder = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        void Render()
        {
            FrameworkElement body;
            if (row.Nested is { } nested) body = NestedHost(nested);
            else if (row.UnionShortIsTag) { var c = new ComboBox { ItemsSource = row.Options, SelectedItem = row.SelectedOption, MinWidth = 240, PlaceholderText = "не выбрано", IsEnabled = row.Editable }; c.SelectionChanged += (_, _) => { if (c.SelectedItem is string t) row.SelectedOption = t; }; body = c; }
            else { var tb = new TextBox { Text = row.Text, IsEnabled = row.Editable }; tb.LostFocus += (_, _) => { row.Text = tb.Text; row.Commit(); }; tb.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { row.Text = tb.Text; row.Commit(); } }; body = tb; }
            var grid = new Grid { ColumnSpacing = 6 }; grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); grid.Children.Add(body);
            if (row.CanSwitchUnion) { var sw = new Button { Content = row.Nested is null ? "Подробно" : "Кратко", Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Top, Command = row.SwitchUnionCmd }; ToolTipService.SetToolTip(sw, "Кратко / подробно"); Grid.SetColumn(sw, 1); grid.Children.Add(sw); }
            holder.Content = grid;
        }
        row.BodyChanged += Render; Render(); return holder;
    }

    FrameworkElement BuildRow(FieldRow row, bool unknown = false)
    {
        FrameworkElement editor; var error = new TextBlock { Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 229, 72, 77)), TextWrapping = TextWrapping.Wrap, Visibility = row.HasError ? Visibility.Visible : Visibility.Collapsed, Text = row.Error, FontSize = 12 };
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FieldRow.Error)) { error.Text = row.Error; error.Visibility = row.HasError ? Visibility.Visible : Visibility.Collapsed; } };
        switch (row.Kind)
        {
            case Kvn.Routing.EditorKind.Bool when !unknown: { var t = new ToggleSwitch { IsOn = row.BoolValue, OnContent = "", OffContent = "", MinWidth = 0, IsEnabled = row.Editable }; t.Toggled += (_, _) => row.BoolValue = t.IsOn; editor = t; break; }
            case Kvn.Routing.EditorKind.Enum or Kvn.Routing.EditorKind.Tag when !unknown: { var c = new ComboBox { ItemsSource = row.Options, SelectedItem = row.SelectedOption, MinWidth = 240, PlaceholderText = row.Kind == Kvn.Routing.EditorKind.Tag ? "не выбрано" : "по умолчанию", IsEnabled = row.Editable }; c.SelectionChanged += (_, _) => { if (c.SelectedItem is string s) row.SelectedOption = s; }; editor = c; break; }
            case Kvn.Routing.EditorKind.Text when !unknown: { var tb = new TextBox { Text = row.Text, PlaceholderText = row.Hint, IsEnabled = row.Editable }; tb.LostFocus += (_, _) => { row.Text = tb.Text; row.Commit(); }; tb.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { row.Text = tb.Text; row.Commit(); } }; editor = tb; break; }
            case Kvn.Routing.EditorKind.Object when !unknown && row.Nested is { } nestedForm: editor = NestedHost(nestedForm); break;
            case Kvn.Routing.EditorKind.Union when !unknown: editor = UnionHost(row); break;
            case Kvn.Routing.EditorKind.ChoiceList when !unknown:
            {
                var flow = new StackPanel { Orientation = Orientation.Vertical, Spacing = 2 };
                foreach (var choice in row.Choices) { var cb = new CheckBox { Content = choice.Label, IsChecked = choice.IsChecked, IsEnabled = row.Editable }; var ch = choice; cb.Click += (_, _) => ch.IsChecked = cb.IsChecked == true; flow.Children.Add(cb); }
                if (row.Choices.Count == 0) flow.Children.Add(new TextBlock { Text = "Нет доступных значений", Opacity = 0.65 });
                editor = flow; break;
            }
            default:
            {
                /* a list of values (18 process names of one rule): ALL of them must be on screen and editable. A TextBox separates lines with \r, the view-model with \n (the owner saw one line of 18, 2026-12-02): both ways are normalised, the box is as tall as its content up to a scrolling maximum, and it fills its column. */
                var lineCount = Math.Max(1, row.Text.Split('\n').Length);
                var tb = new TextBox { AcceptsReturn = true, PlaceholderText = unknown ? "значение в формате JSON" : row.Hint, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Consolas"), MinHeight = Math.Clamp(lineCount * 22 + 20, 70, 320), MaxHeight = 320, MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = row.Editable || unknown };
                tb.Text = row.Text.Replace("\r\n", "\n").Replace('\n', '\r');   /* AFTER AcceptsReturn: a TextBox that is still single-line cuts the text at the first line break (the owner saw one process of 18, 2026-12-02) */
                ScrollViewer.SetHorizontalScrollBarVisibility(tb, ScrollBarVisibility.Auto); ScrollViewer.SetVerticalScrollBarVisibility(tb, ScrollBarVisibility.Auto); tb.LostFocus += (_, _) => { row.Text = tb.Text.Replace("\r\n", "\n").Replace('\r', '\n'); row.Commit(); };
                if (row.Kind == Kvn.Routing.EditorKind.List)
                {
                    var count = new TextBlock { FontSize = 12, Opacity = 0.65, Margin = new Thickness(0, 2, 0, 0) }; void Recount() { var n = tb.Text.Split('\r', '\n').Count(x => x.Trim().Length > 0); count.Text = $"Значений: {n} (по одному на строку)"; }
                    Recount(); tb.TextChanged += (_, _) => Recount(); var withCount = new StackPanel { Spacing = 0 }; withCount.Children.Add(tb); withCount.Children.Add(count); editor = withCount; break;
                }
                editor = tb; break;
            }
        }
        var line = new Grid { ColumnSpacing = 6 }; line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stack = new StackPanel { Spacing = 2 }; stack.Children.Add(editor); stack.Children.Add(error); line.Children.Add(stack);
        if (row.Removable || unknown) { var remove = new Button { Content = "✕", Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Top, Command = row.RemoveCmd }; ToolTipService.SetToolTip(remove, unknown ? "Удалить поле" : "Убрать параметр"); Grid.SetColumn(remove, 1); line.Children.Add(remove); }
        return Labelled(unknown ? $"{row.Name} — неизвестное поле" : row.Label, line, null);
    }
}
#endif
