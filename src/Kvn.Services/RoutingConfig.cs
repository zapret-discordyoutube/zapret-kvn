using System.Text;
using System.Text.Json.Nodes;
using Kvn.Routing;
namespace Kvn.Services;

/// The user's active sing-box config (the original core JSON is the routing and DNS source of truth): read, edit in place, save atomically. Nothing here is a routing policy of the app's own:
/// every operation changes the native JSON and nothing else (a simple rule is an ordinary `route.rules` entry, the bypass list is the TUN inbound's `route_exclude_address`).
public sealed class RoutingConfig(AppPaths paths)
{
    /// The active config changed on disk (an edit, a reset): a running connection must restart to take it.
    public event Action? Changed;
    public string FilePath => paths.TemplateFile;

    /// Makes sure the file exists (first run: the shipped copy) and that it is a JSON object; a pasted-wrong file (a JSON string, a one-element array) is repaired with a backup.
    public (JsonObject? Document, string Text, string Notice) Load()
    {
        paths.EnsureTemplate(); if (!File.Exists(paths.TemplateFile)) return (null, "", "Не найден шаблон sing-box: " + paths.TemplateFile);
        var text = File.ReadAllText(paths.TemplateFile, Encoding.UTF8).TrimStart('﻿'); var (doc, error) = RouteDocument.Parse(text);
        if (doc is not null) return (doc, text, "");
        var repair = ConfigCheck.RepairFile(paths.TemplateFile, text); if (repair is not null) { var (fixedDoc, _) = RouteDocument.Parse(repair.RepairedText); return (fixedDoc, repair.RepairedText, repair.Notice(Path.GetFileName(paths.TemplateFile))); }
        return (null, text, error);
    }

    void Write(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(paths.TemplateFile)!); var tmp = Path.Combine(Path.GetDirectoryName(paths.TemplateFile)!, $".{Path.GetFileName(paths.TemplateFile)}.{Guid.NewGuid():N}.tmp");
        try { File.WriteAllText(tmp, text, new UTF8Encoding(false)); File.Move(tmp, paths.TemplateFile, true); } finally { try { File.Delete(tmp); } catch (IOException) { } }
        Changed?.Invoke();
    }

    /// Saves the text from the raw editor; refused (with the reason) when it is not a JSON object.
    public string SaveText(string text) { var (doc, error) = RouteDocument.Parse(text); if (doc is null) return error; Write(text.EndsWith('\n') ? text : text + "\n"); return ""; }

    /// Edits the document through `edit` and saves it (nothing is written when `edit` throws).
    public void Edit(Action<JsonObject> edit) { var (doc, _, notice) = Load(); if (doc is null) throw new InvalidOperationException(notice.Length > 0 ? notice : "Конфиг sing-box не читается"); edit(doc); Write(RouteDocument.Dump(doc)); }

    /// Back to the shipped template (the whole config).
    public void ResetToStock() { if (!File.Exists(paths.ShippedTemplate)) throw new FileNotFoundException("Нет поставляемого шаблона", paths.ShippedTemplate); Write(File.ReadAllText(paths.ShippedTemplate, Encoding.UTF8)); }

    public JsonObject? Stock() { try { return RouteDocument.Parse(File.ReadAllText(paths.ShippedTemplate, Encoding.UTF8)).Document; } catch (IOException) { return null; } }

    // ---- rules ----
    public static IReadOnlyList<JsonObject> Rules(JsonObject doc) => RouteDocument.SectionItems(doc, "route", "rules").OfType<JsonObject>().ToList();

    /// A rule from the form, put where it belongs: after the service and protective rules at the start.
    public ParsedRule AddSimple(string target, string sites, string ips, string programs, bool exceptRussian)
    {
        ParsedRule parsed = null!; Edit(doc =>
        {
            KnownGeosites.Declare(doc, sites); var tags = RouteDocument.Tags(doc, "rule_set").ToHashSet(); parsed = SimpleRule.Build(target, sites, ips, programs, tags, exceptRussian);
            if (parsed.Rule is null) throw new ArgumentException(string.Join("\n", parsed.Errors));
            var rules = RouteDocument.EnsureSectionItems(doc, "route", "rules"); rules.Insert(SimpleRule.InsertIndex(rules), parsed.Rule);
        });
        return parsed;
    }

    public void RemoveRule(int index) => Edit(doc => { var rules = RouteDocument.SectionItems(doc, "route", "rules"); if (index < 0 || index >= rules.Count) throw new ArgumentOutOfRangeException(nameof(index)); rules.RemoveAt(index); });
    public void MoveRule(int index, int delta) => Edit(doc => { var rules = RouteDocument.SectionItems(doc, "route", "rules"); int to = index + delta; if (index < 0 || index >= rules.Count || to < 0 || to >= rules.Count) return; var item = rules[index]; rules.RemoveAt(index); rules.Insert(to, item); });

    // ---- the TUN bypass list ----
    public IReadOnlyList<string> Bypass() { var (doc, _, _) = Load(); return doc is null ? Array.Empty<string>() : TunBypass.Current(doc); }
    /// Replaces the whole list with the parsed text; returns the errors (nothing is saved while there are any).
    public IReadOnlyList<string> SetBypass(string text)
    {
        var parsed = TunBypass.ParseAddresses(text); if (parsed.Errors.Count > 0) return parsed.Errors;
        Edit(doc => { TunBypass.RemoveFromDocument(doc); if (parsed.Cidrs.Count > 0) TunBypass.AddToDocument(doc, parsed.Cidrs); }); return Array.Empty<string>();
    }
}
