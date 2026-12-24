using System.Text;
using Kvn.Routing;
using Kvn.Runtime;
namespace Kvn.Services;

/// The person's own routing template, brought once into the form the core keeps (owner 2026-12-25: «переведи с сохранением копии и удаляем лишний мусор»). A template nobody edited follows the shipped one by itself (`TemplateSync`);
/// an edited one kept the DNS rules with a `strategy` that the services wrote before 1.0.20, a form sing-box removes in 1.16. The rules, their order and everything else stay the person's.
public static class SavedTemplate
{
    public const string CopySuffix = ".before-dns.bak";

    public sealed record Result(bool Converted, string Copy, int Leftovers);

    /// Call at the start, after the shipped template has been taken over. The copy marks the conversion as done, so a rule the person writes later is never rewritten.
    public static Result Renew(AppPaths paths)
    {
        int leftovers = Sweep(paths); var file = paths.TemplateFile; var copy = file + CopySuffix;
        if (!File.Exists(file) || File.Exists(copy)) return new(false, copy, leftovers);
        var (document, _) = RouteDocument.Parse(File.ReadAllText(file, Encoding.UTF8).TrimStart((char)0xFEFF)); if (document is null || DnsRuleStrategy.Saved(document) is not { } renewed) return new(false, copy, leftovers);
        var tmp = Path.Combine(Path.GetDirectoryName(file)!, $".{Path.GetFileName(file)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tmp, RouteDocument.Dump(renewed), new UTF8Encoding(false)); File.Copy(file, copy);   // the copy last: it means «done», a full disk must not leave it behind
            try { File.Move(tmp, file, true); } catch { File.Delete(copy); throw; }   // not converted: the next start tries again
        }
        finally { try { File.Delete(tmp); } catch (IOException) { } }
        return new(true, copy, leftovers);
    }

    /// Half-written files of a program that was killed while saving a template (`.default.json.<32 hex>.tmp`). Only our own names, only a day old and more; copies and foreign files are not touched.
    static int Sweep(AppPaths paths)
    {
        int gone = 0;
        foreach (var root in new[] { "templates", "templates-installed" }.Select(d => Path.Combine(paths.DataDirectory, d)).Where(Directory.Exists))
            foreach (var path in Directory.GetFiles(root, ".*.json.*.tmp", SearchOption.AllDirectories))
                if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path), @"^\..+\.json\.[0-9a-f]{32}\.tmp$") && File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-1)) try { File.Delete(path); gone++; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return gone;
    }
}
