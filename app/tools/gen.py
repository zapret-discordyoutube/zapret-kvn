#!/usr/bin/env python3
"""Generate WPF and WinUI 3 XAML from one page template dialect.
Dialect: {{R:Key}} theme resource, <Icon/>, <Toggle/>, <Row>, <PageHeader>, {Vis P}, {NotVis P}, {Txt P}, Hint="..." """
import re, sys, os, glob
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
attr_re = re.compile(r'(\w[\w.:]*)="((?:[^"\\]|\\.)*)"')

def attrs(s): return dict(attr_re.findall(s))
def rest(s, drop=()):
    return ' '.join(f'{k}="{v}"' for k, v in attr_re.findall(s) if k not in drop)

def icon(fw, a):
    g = a['Glyph']; size = a.get('Size', '16'); extra = rest(' '.join(f'{k}="{v}"' for k, v in a.items()), ('Glyph', 'Size'))
    if fw == 'winui': return f'<FontIcon Glyph="&#x{g};" FontSize="{size}" {extra}/>'
    return f'<TextBlock FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Text="&#x{g};" FontSize="{size}" {extra}/>'

def toggle(fw, a):
    b = a['Bind']; extra = rest(' '.join(f'{k}="{v}"' for k, v in a.items()), ('Bind',))
    if fw == 'winui': return f'<ToggleSwitch IsOn="{{Binding {b}, Mode=TwoWay}}" OnContent="" OffContent="" MinWidth="0" {extra}/>'
    return f'<ToggleButton Style="{{StaticResource Switch}}" IsChecked="{{Binding {b}, Mode=TwoWay}}" {extra}/>'

def row(fw, a, inner):
    ic = ''
    if 'Icon' in a: ic = icon(fw, {'Glyph': a['Icon'], 'Size': '20', 'Margin': '0,0,16,0', 'VerticalAlignment': 'Center', 'Grid.Column': '0'})
    desc = f'<TextBlock Text="{a["Desc"]}" Style="{{StaticResource Muted}}" TextWrapping="Wrap"/>' if 'Desc' in a else ''
    mh = ' ' + ' '.join(f'{k}="{v}"' for k, v in a.items() if k not in ('Icon', 'Title', 'Desc'))
    return (f'<Border Style="{{StaticResource RowCard}}"{mh}><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>'
            f'{ic}<StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{a.get("Title","")}"/>{desc}</StackPanel>'
            f'<StackPanel Grid.Column="2" Orientation="Horizontal" VerticalAlignment="Center" Margin="12,0,0,0">{inner}</StackPanel></Grid></Border>')

TAB_CHILDREN = {'RulesPage', 'BypassPage', 'CheckPage', 'ConfigPage', 'ServersPage', 'SubscriptionsPage', 'ServicesPage', 'LogsPage', 'SharingPage', 'SettingsPage', 'UpdatesPage', 'AboutPage', 'AboutUsPage'}

def header(fw, a, inner, cls=''):
    """Compact page header. Pages inside a tab host get a slim action row only (the destination title is in the tab bar)."""
    sub = a.get("Sub", "")
    if cls in TAB_CHILDREN:
        if not inner.strip() and not sub: return ''
        subtb = f'<TextBlock Text="{sub}" Style="{{StaticResource Muted}}" VerticalAlignment="Center"/>' if sub else ''
        return (f'<Grid Margin="0,0,0,10"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>{subtb}'
                f'<StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">{inner}</StackPanel></Grid>')
    subtb = f'<TextBlock Text="{sub}" Style="{{StaticResource Muted}}" VerticalAlignment="Bottom" Margin="14,0,0,5"/>' if sub else ''
    return (f'<Grid Margin="0,0,0,14"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>'
            f'<StackPanel Orientation="Horizontal"><TextBlock Text="{a.get("Title","")}" Style="{{StaticResource PageTitle}}"/>{subtb}</StackPanel>'
            f'<StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">{inner}</StackPanel></Grid>')

def convert(fw, s, cls):
    s = re.sub(r'<Row\b([^>]*?)/>', lambda m: row(fw, attrs(m.group(1)), ''), s)
    s = re.sub(r'<Row\b([^>]*?)(?<!/)>(.*?)</Row>', lambda m: row(fw, attrs(m.group(1)), m.group(2)), s, flags=re.S)
    s = re.sub(r'<PageHeader\b([^>]*?)/>', lambda m: header(fw, attrs(m.group(1)), '', cls), s)
    s = re.sub(r'<PageHeader\b([^>]*?)(?<!/)>(.*?)</PageHeader>', lambda m: header(fw, attrs(m.group(1)), m.group(2), cls), s, flags=re.S)
    s = re.sub(r'<Icon\b([^>]*?)/>', lambda m: icon(fw, attrs(m.group(1))), s)
    s = re.sub(r'<Toggle\b([^>]*?)/>', lambda m: toggle(fw, attrs(m.group(1))), s)
    s = re.sub(r'\{\{R:(\w+)\}\}', (lambda m: '{ThemeResource %s}' % m.group(1)) if fw == 'winui' else (lambda m: '{DynamicResource %s}' % m.group(1)), s)
    # compiled bindings (x:Bind) for the row template of a big list: reflection-free, ONE-TIME for what never changes in a row. XB/XT = one-way/one-time value, XVis/XVisT = visibility, XBrush/XBrushT = through a converter.
    s = re.sub(r'\{XB ([\w.]+)\}', r'{x:Bind \1, Mode=OneWay}', s); s = re.sub(r'\{XT ([\w.]+)\}', r'{x:Bind \1, Mode=OneTime}', s)
    s = re.sub(r'\{XVis ([\w.]+)\}', r'{x:Bind \1, Mode=OneWay, Converter={StaticResource Vis}}', s); s = re.sub(r'\{XVisT ([\w.]+)\}', r'{x:Bind \1, Mode=OneTime, Converter={StaticResource Vis}}', s)
    s = re.sub(r'\{XBrush (\w+) ([\w.]+)\}', r'{x:Bind \2, Mode=OneWay, Converter={StaticResource \1}}', s); s = re.sub(r'\{XBrushT (\w+) ([\w.]+)\}', r'{x:Bind \2, Mode=OneTime, Converter={StaticResource \1}}', s)
    s = re.sub(r'\{Vis ([\w.]+)\}', r'{Binding \1, Converter={StaticResource Vis}}', s)
    s = re.sub(r'\{NotVis ([\w.]+)\}', r'{Binding \1, Converter={StaticResource Vis}, ConverterParameter=not}', s)
    s = re.sub(r'\{Txt ([\w.]+)\}', r'{Binding \1, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}', s)
    s = re.sub(r'\{Brush (\w+) ([\w.]+)\}', r'{Binding \2, Converter={StaticResource \1}}', s)
    if fw == 'winui': s = re.sub(r'\sHint="', ' PlaceholderText="', s)
    else:
        s = re.sub(r'\sHint="[^"]*"', '', s); s = s.replace('SelectionMode="None"', 'SelectionMode="Single"')
    s = s.replace('x:Class="CLASS"', f'x:Class="Kvn.Ui.Pages.{cls}"')
    return s

BUTTON_RE = re.compile(r'<(Button|ToggleButton|HyperlinkButton|RepeatButton|DropDownButton)\b((?:[^>"]|"[^"]*")*)(?<!/)>(.*?)</\1>', re.S)
NAMELESS = []

def name_buttons(s, page):
    """A button whose content is not plain text (an icon beside a text, or an icon alone) has no name for a screen reader and for UI Automation: it takes the
    text beside the icon, otherwise its hint. A button with neither is printed at the end."""
    def one(m):
        tag, a, inner = m.groups()
        if 'AutomationProperties.Name' in a or '.Name>' in inner or ' Content="' in a: return m.group(0)
        texts = [t for t in re.findall(r'<TextBlock\b[^>]*?\sText="([^"]*)"', inner) if t and not t.startswith('&#x')]
        # a bound glyph (a star, a folder) is not a name
        texts = [t for t in texts if not re.search(r'Glyph|Star|Icon|Mark|Arrow|Chevron', t)]
        hint = attrs(a).get('ToolTipService.ToolTip', '')
        name = texts[0] if texts else hint
        if not name:
            if inner.lstrip().startswith('<'): NAMELESS.append(f'{page}: {a.strip()[:110]}')
            return m.group(0)
        return f'<{tag} AutomationProperties.Name="{name}"{a}>{inner}</{tag}>'
    return BUTTON_RE.sub(one, s)

def main():
    fws = ('wpf', 'winui') if '--wpf' in sys.argv else ('winui',)
    for fw in fws:
        out = os.path.join(ROOT, fw, 'Gen'); os.makedirs(out, exist_ok=True)
        for f in os.listdir(out): os.remove(os.path.join(out, f))
        for kind, folder in (('Pages', 'pages'), ('Dialogs', 'dialogs')):
            for p in sorted(glob.glob(os.path.join(ROOT, folder, '*.xaml.tpl'))):
                name = os.path.basename(p)[:-len('.xaml.tpl')]
                src = open(p, encoding='utf-8').read()
                ns = 'Pages' if kind == 'Pages' else 'Dialogs'
                src = src.replace('x:Class="CLASS"', f'x:Class="Kvn.Ui.{ns}.{name}"')
                open(os.path.join(out, name + '.xaml'), 'w', encoding='utf-8').write(name_buttons(convert(fw, src, name), name))
                hand = os.path.join(ROOT, 'ui-shared', kind, name + '.xaml.cs')
                if not os.path.exists(hand):
                    kinds = 'UserControl'
                    open(os.path.join(out, name + '.xaml.cs'), 'w', encoding='utf-8').write(
                        f'namespace Kvn.Ui.{ns};\npublic partial class {name} : {"System.Windows.Controls" if fw=="wpf" else "Microsoft.UI.Xaml.Controls"}.UserControl\n{{ public {name}() {{ InitializeComponent(); }} }}\n')
    print('generated')
    for n in NAMELESS: print('no name for a screen reader:', n)
main()
