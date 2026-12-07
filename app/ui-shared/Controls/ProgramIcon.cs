#if !WPF
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
namespace Kvn.Ui.Controls;

/// The icon of a program by its file (the «Программы» page and the dashboard block, owner 2026-12-07: «nice app icons»). The shell's own picture of the exe is taken once, saved as a small file in
/// `%APPDATA%\ZapretKVN-next\icons` and reused, so the saved history keeps its icons after the program is gone and a row never waits for the disk twice. Until it is there, and for a program whose
/// file is unknown or has no icon, a rounded tile with the first letter of its name, in a colour of its own, stands in.
public sealed class ProgramIcon : Grid
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(nameof(Path), typeof(string), typeof(ProgramIcon), new PropertyMetadata("", (d, _) => ((ProgramIcon)d).Load()));
    public static readonly DependencyProperty LetterProperty = DependencyProperty.Register(nameof(Letter), typeof(string), typeof(ProgramIcon), new PropertyMetadata("?", (d, _) => ((ProgramIcon)d).Paint()));
    public string Path { get => (string)GetValue(PathProperty); set => SetValue(PathProperty, value); }
    public string Letter { get => (string)GetValue(LetterProperty); set => SetValue(LetterProperty, value); }

    static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, Task<string?>> Pending = new(StringComparer.OrdinalIgnoreCase);
    static readonly string Dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZapretKVN-next", "icons");
    static readonly Windows.UI.Color[] Palette = { Windows.UI.Color.FromArgb(255, 0x5B, 0x8D, 0xEF), Windows.UI.Color.FromArgb(255, 0x2E, 0xC2, 0x7E), Windows.UI.Color.FromArgb(255, 0xE0, 0x8E, 0x2B), Windows.UI.Color.FromArgb(255, 0xC0, 0x5C, 0xD6), Windows.UI.Color.FromArgb(255, 0xE0, 0x55, 0x6B), Windows.UI.Color.FromArgb(255, 0x26, 0xA6, 0xB8), Windows.UI.Color.FromArgb(255, 0x8A, 0x78, 0xE8), Windows.UI.Color.FromArgb(255, 0x6E, 0x9E, 0x3A) };

    readonly Border _tile = new() { CornerRadius = new CornerRadius(8) };
    readonly TextBlock _letter = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.White) };
    readonly Image _image = new() { Stretch = Stretch.Uniform };
    int _generation;

    public ProgramIcon()
    {
        _tile.Child = _letter; Children.Add(_tile); Children.Add(_image);
        SizeChanged += (_, e) => { _letter.FontSize = Math.Max(10, e.NewSize.Height * 0.48); _tile.CornerRadius = new CornerRadius(Math.Max(4, e.NewSize.Height * 0.26)); };
        Paint();
    }

    void Paint()
    {
        var l = string.IsNullOrEmpty(Letter) ? "?" : Letter; _letter.Text = l;
        int h = 0; foreach (var c in l) h = h * 31 + c; _tile.Background = new SolidColorBrush(Palette[(h & 0x7fffffff) % Palette.Length]);
    }

    async void Load()
    {
        int generation = ++_generation; var path = Path ?? "";
        _image.Source = null; _tile.Visibility = Visibility.Visible;
        if (path.Length == 0) return;
        if (Cache.TryGetValue(path, out var known)) { Show(known); return; }
        string? file;
        try
        {
            Task<string?> task; lock (Pending) { if (!Pending.TryGetValue(path, out task!)) Pending[path] = task = Extract(path); }
            file = await task;
        }
        catch (Exception) { file = null; }
        ImageSource? source = null;
        if (file is not null) try { source = new BitmapImage(new Uri(file)) { DecodePixelWidth = 64 }; } catch (Exception) { source = null; }
        Cache[path] = source;
        if (generation == _generation) Show(source);
    }

    void Show(ImageSource? source) { _image.Source = source; _tile.Visibility = source is null ? Visibility.Visible : Visibility.Collapsed; }

    /// The cached picture of this file, taken from the shell the first time (off the window thread for the disk work). Null: the file is gone or has no picture.
    static async Task<string?> Extract(string path)
    {
        var name = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..20] + ".png";
        var cached = System.IO.Path.Combine(Dir, name);
        if (File.Exists(cached) && new FileInfo(cached).Length > 0) return cached;
        if (!File.Exists(path)) return null;
        var storage = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        using var thumb = await storage.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 64, Windows.Storage.FileProperties.ThumbnailOptions.UseCurrentScale);
        if (thumb is null || thumb.Size == 0) return null;
        Directory.CreateDirectory(Dir);
        var tmp = cached + ".tmp";
        using (var input = thumb.AsStreamForRead()) using (var output = File.Create(tmp)) await input.CopyToAsync(output);
        File.Move(tmp, cached, true); return cached;
    }
}
#endif
