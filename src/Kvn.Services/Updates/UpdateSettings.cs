using System.Diagnostics;
namespace Kvn.Services.Updates;

/// Where this build looks for its updates and whom it trusts. The Dev line is a separate product on its own channel: a stable client never offers it and it never offers a stable build. The public keys are the ones of the Python app (the private
/// halves are the owner's, never in the repository); a release is accepted only with a signed list made with one of them.
public static class UpdateSettings
{
    /// The update channel of THIS build: `stable` or `dev`, written into `app\channel.txt` by the pack (a Dev package says dev, a stable one says stable); a copy without the file is a Dev build, the safe default (it can never be handed a stable list by mistake, and a stable copy never sees a Dev list).
    public static string Channel { get; } = ReadChannel(AppContext.BaseDirectory);
    /// The product of the signed lists and of the pointer of the channel: the Dev line is its own product, the stable line carries the name the old app had (`zapret-kvn`), so the signed lists stay the same kind.
    public static string Product { get; } = Channel == "stable" ? "zapret-kvn" : "zapret-kvn-next";
    public static string ReadChannel(string folder) { try { return File.ReadAllText(Path.Combine(folder, "channel.txt")).Trim().ToLowerInvariant() == "stable" ? "stable" : "dev"; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "dev"; } }
    /// The release list read only when no pointer source answers (the owner's network 2026-12-05: git.zapret.moe and raw.githubusercontent.com refused TLS while api.github.com answered). Each channel reads the repository its releases are in: Dev
    /// builds are published to `zapret-kvn-next`, stable ones to `zapret-kvn`. A stable app reading the Dev repository found a Dev list and refused it («список выпуска для zapret-kvn-next/dev, а нужен zapret-kvn/stable») every check.
    public static string FeedUrl => FeedUrlOf(Channel);
    public static string FeedUrlOf(string channel) => channel == "stable" ? "https://api.github.com/repos/zapret-discordyoutube/zapret-kvn/releases?per_page=10" : "https://api.github.com/repos/zapret-discordyoutube/zapret-kvn-next/releases?per_page=10";
    /// The pointer files of a channel (docs/design/update-system-v2.md): raw files of the branch `update-channels` of the repository on Forgejo and on its GitHub mirror, both asked at once; the newest valid pointer wins.
    public static readonly IReadOnlyList<string> PointerSources = new[] { "https://git.zapret.moe/zapretkvn/zapret-kvn/raw/branch/update-channels/", "https://raw.githubusercontent.com/zapret-discordyoutube/zapret-kvn/update-channels/" };
    public static readonly IReadOnlyDictionary<string, byte[]> TrustedKeys = new Dictionary<string, byte[]>
    {
        ["kvn-2026a"] = Convert.FromBase64String("StnbabfKxv5ppg6qVBBMfJKY2j0LqG+IMtjRq3uYihE="), ["kvn-reserve-1"] = Convert.FromBase64String("m+YPRcb0w92jeopD6BjPj6TvsAh97GdAwBytFcZOrIM="),
    };
    static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase) { "api.github.com", "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com", "github-releases.githubusercontent.com", "raw.githubusercontent.com", "git.zapret.moe" };
    /// Files of a release come over HTTPS from GitHub only; the signed list, not the address, decides what is believed.
    public static bool IsTrustedUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && Hosts.Contains(u.Host);

    /// The installed version as four numbers (`0.9.0.N`): the Dev line numbers its builds in the fourth.
    public static string InstalledVersion() { var v = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 9, 0, 0); return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}.{Math.Max(0, v.Revision)}"; }

    /// The folder the installer has to write into: the package root. The app runs from `<root>\\app\\` (the small launcher `ZapretKVN.exe` sits in the root), so a caller that passes the app's own folder gets its parent.
    public static string PackageRoot(string appDirectory)
    {
        var dir = appDirectory.TrimEnd('\\', '/');
        return string.Equals(Path.GetFileName(dir), "app", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(dir) is { Length: > 0 } parent && File.Exists(Path.Combine(parent, "ZapretKVN.exe")) ? parent : dir;
    }

    /// The arguments of a silent update by the installer: no window (`/S`), the same folder as the running copy, and `/RUN` so that the installer starts the program again when it is done.
    public static IReadOnlyList<string> InstallerArguments(string appDirectory) => new[] { "/S", "/RUN", "/DIR=" + PackageRoot(appDirectory) };

    /// Start the installer of a downloaded update silently over the current installation; the caller then closes the app (the installer replaces its files and starts it again).
    public static void LaunchInstaller(string installerPath, string appDirectory)
    {
        var psi = new ProcessStartInfo(installerPath) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var a in InstallerArguments(appDirectory)) psi.ArgumentList.Add(a);
        Process.Start(psi);
    }
}
