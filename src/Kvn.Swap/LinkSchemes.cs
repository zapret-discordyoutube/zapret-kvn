using Microsoft.Win32;
namespace Kvn.Swap;

/// Links that open the program (`zapretkvn://import?url=…`, `happ://add/…` and the like, see `Kvn.Services.QuickLink`), registered for all users. Our own scheme is always ours; a scheme of another client or a server link is taken only while nobody else has it,
/// and it is given back at the uninstall. Written by the installer and by the installed program at its start (an update by files runs no installer). A portable copy registers nothing.
///
/// The link comes from anywhere, and the program runs with administrator rights: Windows puts the text into the command line as it is, so a quote inside it could add switches of its own (`--uninstall`). Therefore the command starts with `--link`,
/// the launcher looks at that word first, takes ONE argument after it, and drops the link unless every character is one a link may have.
public static class LinkSchemes
{
    public const string Own = "zapretkvn", Switch = "--link", Mark = "ZapretKvnCopy";
    public static readonly string[] Others = { "happ", "incy", "v2raytun", "v2rayng", "v2box", "hiddify", "sing-box", "streisand", "karing", "vless", "vmess", "trojan", "ss", "hysteria", "hysteria2", "hy2", "tuic", "naive+https" };
    const int MaxChars = 8192;

    /// The link when it is one of ours and holds only the characters of a link (letters, digits and the signs of RFC 3986); otherwise null.
    public static string? Safe(string? link)
    {
        var text = link ?? ""; if (text.Length is 0 or > MaxChars) return null;
        int at = text.IndexOf("://", StringComparison.Ordinal); if (at <= 0) return null; var scheme = text[..at].ToLowerInvariant(); if (scheme != Own && !Others.Contains(scheme)) return null;
        return text.All(c => c > 0x7f ? !char.IsWhiteSpace(c) && !char.IsControl(c) : char.IsAsciiLetterOrDigit(c) || "-._~:/?#[]@!$&'()*+,;=%|".Contains(c)) ? text : null;
    }

    /// What the launcher keeps of its command line when it was started by a link: `--link <link>` or nothing at all, whatever else stood there.
    public static string[]? Arguments(string[] args) => args.Length == 0 || args[0] != Switch ? null : Safe(args.Length > 1 ? args[1] : null) is { } link ? new[] { Switch, link } : Array.Empty<string>();

    public static string CommandOf(string root) => "\"" + Path.Combine(root, AppSwap.LauncherName) + "\" " + Switch + " \"%1\"";

    /// Registers the copy in `root`; returns the schemes that were written now (none = everything is as it should be). `classes` is for tests.
    public static IReadOnlyList<string> Register(string root, RegistryKey? classes = null)
    {
        var written = new List<string>(); using var machine = classes is null ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64) : null; using var made = machine?.CreateSubKey(@"Software\Classes"); var at = classes ?? made!;
        foreach (var scheme in Others.Prepend(Own))
        {
            using (var mine = at.OpenSubKey(scheme))
            {
                bool ours = mine?.GetValue(Mark) is not null && CommandIn(mine).Contains(AppSwap.LauncherName, StringComparison.OrdinalIgnoreCase);
                if (ours && CommandIn(mine!) == CommandOf(root)) continue;
                if (!ours && scheme != Own && (mine is not null || classes is null && Taken(scheme))) continue;
            }
            using var key = at.CreateSubKey(scheme); key.SetValue("", "URL:Zapret KVN"); key.SetValue("URL Protocol", ""); key.SetValue(Mark, root);
            using (var icon = key.CreateSubKey("DefaultIcon")) icon.SetValue("", Path.Combine(root, AppSwap.LauncherName) + ",0");
            using (var command = key.CreateSubKey(@"shell\open\command")) command.SetValue("", CommandOf(root));
            written.Add(scheme);
        }
        return written;
    }

    /// Takes away what `Register` wrote for this copy; a scheme another program took over since stays.
    public static void Unregister(string root, RegistryKey? classes = null)
    {
        using var machine = classes is null ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64) : null; using var opened = machine?.OpenSubKey(@"Software\Classes", true); var at = classes ?? opened; if (at is null) return;
        foreach (var scheme in Others.Prepend(Own))
        {
            bool ours; using (var key = at.OpenSubKey(scheme)) ours = key?.GetValue(Mark) is not null && CommandIn(key) == CommandOf(root);
            if (ours) at.DeleteSubKeyTree(scheme, false);
        }
    }

    /// Is this the copy installed for all users (the one in «Приложения»)?
    public static bool IsInstalled(string root)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64); using var key = machine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\ZapretKVN");
        return (key?.GetValue("InstallLocation") as string)?.Trim().TrimEnd('\\') is { Length: > 3 } dir && string.Equals(Path.GetFullPath(dir), Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    static string CommandIn(RegistryKey key) { using var command = key.OpenSubKey(@"shell\open\command"); return command?.GetValue("") as string ?? ""; }
    /// The person's own choice (HKCU) and the machine's together: whoever has it keeps it.
    static bool Taken(string scheme) { using var key = Registry.ClassesRoot.OpenSubKey(scheme); return key is not null; }
}
