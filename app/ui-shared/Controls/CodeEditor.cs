#if !WPF
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
namespace Kvn.Ui.Controls;

/// A code editor that behaves like the one in VS Code, because it IS that editor (Monaco) inside a WebView2: find and replace (Ctrl+F, Ctrl+H), the right-click menu, copy, cut and paste, selection of lines and columns, several cursors (Alt+click, Ctrl+D), folding,
/// bracket matching, a minimap, undo and redo, and for JSON the schema of the pinned sing-box core: errors underlined, completion of keys and values. The files are shipped with the app (`monaco\`): nothing is loaded from the internet.
/// Where WebView2 is not installed the control falls back to a plain text box with the same `Text`, so a page never loses its field.
public sealed class CodeEditor : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(CodeEditor), new PropertyMetadata("", (d, e) => ((CodeEditor)d).TextChangedFromApp((string)e.NewValue)));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value ?? ""); }

    /// `json` or `plaintext`.
    public string Language { get; set; } = "plaintext";
    public bool IsReadOnly { get; set; }
    public bool WordWrap { get; set; }
    /// The JSON schema file to complete and check against (JSON only).
    public string? SchemaFile { get; set; }
    public bool Minimap { get; set; } = true;

    /// Ctrl+S inside the editor.
    public event Action? SaveRequested;
    /// Number of errors the editor underlines (JSON schema and syntax): 0 when clean or when it is not JSON.
    public int ErrorCount { get; private set; }
    public event Action<int>? ErrorsChanged;

    readonly Microsoft.UI.Xaml.Controls.WebView2 _web = new(); readonly TextBox _plain = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), FontSize = 12 };
    bool _started, _ready, _plainMode, _fromEditor;

    public CodeEditor() { HorizontalContentAlignment = HorizontalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch; Loaded += async (_, _) => await StartAsync(); }

    async Task StartAsync()
    {
        if (_started) return; _started = true;
        try
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "monaco"); if (!File.Exists(Path.Combine(folder, "host.html"))) throw new FileNotFoundException("monaco");
            Content = _web; await _web.EnsureCoreWebView2Async(); var core = _web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("kvn.editor", folder, Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
            core.Settings.AreBrowserAcceleratorKeysEnabled = false; core.Settings.IsStatusBarEnabled = false; core.Settings.AreDevToolsEnabled = false; core.Settings.IsZoomControlEnabled = false; core.Settings.IsPinchZoomEnabled = false;
            core.WebMessageReceived += (_, e) => OnMessage(e.WebMessageAsJson);
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://kvn.editor/", StringComparison.Ordinal)) e.Cancel = true; };   // the page never navigates away
            core.NewWindowRequested += (_, e) => e.Handled = true;
            _web.Source = new Uri("https://kvn.editor/host.html");
        }
        catch (Exception e) when (e is not OperationCanceledException) { Trace("plain fallback: " + e.GetType().Name + ": " + e.Message); UsePlain(); }
    }

    void UsePlain()
    {
        _plainMode = true; _plain.Text = Text; _plain.IsReadOnly = IsReadOnly; _plain.TextWrapping = WordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _plain.TextChanged += (_, _) => { if (_fromEditor) return; _fromEditor = true; Text = _plain.Text; _fromEditor = false; }; Content = _plain;
    }

    static void Trace(string line) { if (Environment.GetEnvironmentVariable("KVN_EDITOR_LOG") is { Length: > 0 } path) { try { File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}"); } catch (IOException) { } } }   // a test hook: what the editor reported

    void OnMessage(string json)
    {
        using var doc = JsonDocument.Parse(json); var root = doc.RootElement; var type = root.GetProperty("t").GetString(); Trace(type == "changed" ? $"changed {root.GetProperty("text").GetString()?.Length} chars" : type == "markers" ? $"markers errors={root.GetProperty("errors").GetInt32()} warnings={root.GetProperty("warnings").GetInt32()}" : type ?? "");
        switch (type)
        {
            case "ready": _ready = true; SendInit(); break;
            case "changed": _fromEditor = true; try { Text = root.GetProperty("text").GetString() ?? ""; } finally { _fromEditor = false; } break;
            case "save": SaveRequested?.Invoke(); break;
            case "markers": { int errors = root.GetProperty("errors").GetInt32(); if (errors != ErrorCount) { ErrorCount = errors; ErrorsChanged?.Invoke(errors); } break; }
        }
    }

    bool Dark => ActualTheme == ElementTheme.Dark || (ActualTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
    string Background() { var c = ((Microsoft.UI.Xaml.Media.SolidColorBrush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"]).Color; return $"#{c.R:x2}{c.G:x2}{c.B:x2}"; }

    void Send(object message) { try { _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message)); } catch (Exception) { /* the page is gone: the app is closing */ } }

    void SendInit()
    {
        Send(new { t = "init", text = Text, language = Language, readOnly = IsReadOnly, dark = Dark, background = Background(), wordWrap = WordWrap, minimap = Minimap, fontSize = 13 });
        if (Language == "json" && SchemaFile is { } file && File.Exists(file)) { try { Send(new { t = "schema", text = File.ReadAllText(file) }); } catch (IOException) { } }
        ActualThemeChanged += (_, _) => Send(new { t = "theme", dark = Dark, background = Background() });
    }

    void TextChangedFromApp(string value)
    {
        if (_fromEditor) return;
        if (_plainMode) { if (_plain.Text != value) { _fromEditor = true; _plain.Text = value; _fromEditor = false; } return; }
        if (_ready) Send(new { t = "text", text = value });
    }

    public void FocusEditor() { if (_plainMode) _plain.Focus(FocusState.Programmatic); else Send(new { t = "focus" }); }
}
#endif
