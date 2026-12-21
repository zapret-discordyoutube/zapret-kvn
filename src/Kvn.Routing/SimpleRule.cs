using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Routing;

public sealed record ParsedRule(JsonObject? Rule, IReadOnlyList<string> Errors, string Summary = "");

/// "A simple rule": sites, IP addresses and programs as lines, turned into a NATIVE sing-box rule (port of `singbox_config/simple_rule.py`). A form for people who come from v2rayN: one value per
/// line, v2rayN syntax understood as it is. The result is an ordinary `route.rules` rule, no format of our own on top of the core's JSON.
/// In the core, conditions of different kinds are ANDed (a site AND a program); in the form a person expects "anything from the list", so sites/IPs and programs are put into a logical OR rule.
/// "Except Russian sites" is the same rule AND NOT a Russian destination (an ordinary logical rule with `invert`, visible in the editor).
public static class SimpleRule
{
    /// Where to send: an outbound of `route`, or a block (`reject` does not depend on the block outbound).
    public const string Block = "__block__";
    public static readonly string[] RussianRuleSets = { "geosite-category-ru", "geoip-ru" }, RussianDomainSuffixes = { "ru", "xn--p1ai", "su" };
    static readonly string[] ServiceActions = { "sniff", "hijack-dns" };
    static readonly HashSet<char> RegexMeta = new("\\.+*?()|[]{}^$");
    static readonly Regex NamePattern = new(@"^\(\?i\)\(\^\|\[\\\\/\]\)(.+)\$$", RegexOptions.Compiled), PathPattern = new(@"^\(\?i\)\^(.+)\$$", RegexOptions.Compiled), FolderPattern = new(@"^\(\?i\)\^(.+\\\\)\.\+\$$", RegexOptions.Compiled);
    static readonly Regex Split = new(@"[\s,;]+", RegexOptions.Compiled);

    /// Programs: one per line or comma separated (a space can be part of a file name).
    static List<string> Lines(string text) { var values = new List<string>(); foreach (var raw in Kvn.Import.LinkParser.SplitLines(text.Replace(",", "\n"))) { var v = raw.Trim(); if (v.Length > 0 && !v.StartsWith('#')) values.Add(v); } return values; }

    /// Sites and IPs: lines, commas, ';' and spaces; "regexp:" as a whole line.
    static List<string> Tokens(string text)
    {
        var values = new List<string>();
        foreach (var raw in Kvn.Import.LinkParser.SplitLines(text))
        {
            var line = raw.Trim(); if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("regexp:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("regex:", StringComparison.OrdinalIgnoreCase)) values.Add(line);
            else values.AddRange(Split.Split(line).Where(p => p.Length > 0));
        }
        return values;
    }

    static void Add(JsonObject fields, string key, string value)
    {
        if (fields[key] is not JsonArray bucket) { bucket = new JsonArray(); fields[key] = bucket; }
        if (!bucket.Any(x => x?.ToString() == value)) bucket.Add(value);
    }

    /// `https://www.Пример.рф:443/x` → `xn--e1afmkfd.xn--p1ai` (for comparing with the SNI). As in the full form plus a v2rayN convenience: "www." is dropped, the rule covers all subdomains anyway.
    public static string NormalizeDomain(string value)
    {
        var text = ListValues.NormalizeDomain(value); if (text.StartsWith("www.") && text.Count(c => c == '.') >= 2) text = text[4..]; return text;
    }

    static string? RuleSetTag(string prefix, string name, ISet<string> ruleSets) { var tag = $"{prefix}-{name.Trim().ToLowerInvariant()}"; return ruleSets.Contains(tag) ? tag : null; }

    /// The lists named as `geosite:NAME` in the field of sites, in order.
    public static IEnumerable<string> GeositeNames(string text) => Tokens(text).Where(t => t.StartsWith("geosite:", StringComparison.OrdinalIgnoreCase)).Select(t => t[8..].Trim().ToLowerInvariant()).Where(n => n.Length > 0).Distinct();

    public static void ParseSites(string text, ISet<string> ruleSets, JsonObject fields, List<string> errors)
    {
        foreach (var value in Tokens(text))
        {
            int colon = value.IndexOf(':'); var kind = colon >= 0 ? value[..colon].Trim().ToLowerInvariant() : ""; var rest = colon >= 0 ? value[(colon + 1)..] : value;
            if (kind == "geosite") { var tag = RuleSetTag("geosite", rest, ruleSets); if (tag is null) errors.Add($"Нет набора «geosite-{rest.Trim().ToLowerInvariant()}» — добавьте его в «Наборах правил»."); else Add(fields, "rule_set", tag); }
            else if (kind == "full") { var d = NormalizeDomain(rest); if (ListValues.DomainRe.IsMatch(d)) Add(fields, "domain", d); else errors.Add($"Не похоже на адрес сайта: {value}"); }
            else if (kind == "keyword") { var w = rest.Trim().ToLowerInvariant(); if (w.Length > 0) Add(fields, "domain_keyword", w); else errors.Add($"Пустое слово: {value}"); }
            else if (kind is "regexp" or "regex")
            {
                try { _ = new Regex(rest.Trim()); Add(fields, "domain_regex", rest.Trim()); } catch (ArgumentException) { errors.Add($"Ошибка в регулярном выражении: {value}"); }
            }
            else
            {
                var domain = NormalizeDomain(kind == "domain" ? rest : value);
                if (kind != "domain" && !domain.Contains('.') && domain.All(char.IsAscii) && domain.Replace("-", "").Length > 0 && domain.Replace("-", "").All(char.IsAsciiLetterOrDigit)) Add(fields, "domain_keyword", domain);
                else if (ListValues.DomainRe.IsMatch(domain)) Add(fields, "domain_suffix", domain);
                else errors.Add($"Не похоже на адрес сайта: {value}");
            }
        }
    }

    public static void ParseIps(string text, ISet<string> ruleSets, JsonObject fields, List<string> errors)
    {
        foreach (var value in Tokens(text))
        {
            int colon = value.IndexOf(':');
            if (colon >= 0 && value[..colon].Trim().ToLowerInvariant() == "geoip")
            {
                var name = value[(colon + 1)..].Trim().ToLowerInvariant();
                if (name == "private") { fields["ip_is_private"] = true; continue; }
                var tag = RuleSetTag("geoip", name, ruleSets); if (tag is null) errors.Add($"Нет набора «geoip-{name}» — добавьте его в «Наборах правил»."); else Add(fields, "rule_set", tag);
                continue;
            }
            if (Cidr.TryParse(value.Trim(), out var network)) Add(fields, "ip_cidr", network.ToString()); else errors.Add($"Не похоже на IP-адрес или подсеть: {value}");
        }
    }

    static string RegexEscape(string text) => string.Concat(text.Select(c => RegexMeta.Contains(c) ? "\\" + c : c.ToString()));
    static string Unescape(string pattern) => Regex.Replace(pattern, @"\\(.)", "$1", RegexOptions.Singleline);

    /// A line that names a folder: it ends with a slash or with `\*` (`C:\Games\World of Warcraft\`).
    public static bool IsFolderEntry(string value) { var t = value.Trim().Trim('"'); return t.EndsWith('\\') || t.EndsWith('/') || t.EndsWith("\\*") || t.EndsWith("/*"); }

    /// A program name or path as a case-insensitive regular expression. A folder (a line ending with a slash) means all programs from it and from the folders below it in one rule: a game has dozens of processes.
    public static string ProcessPattern(string value)
    {
        var name = value.Trim().Trim('"');
        if (IsFolderEntry(name)) { var folder = name.TrimEnd('*').Replace('/', '\\').TrimEnd('\\'); return $"(?i)^{RegexEscape(folder + '\\')}.+$"; }
        if (name.Contains('\\') || name.Contains('/')) return $"(?i)^{RegexEscape(name)}$";
        if (!name.Contains('.')) name += ".exe";
        return $"(?i)(^|[\\\\/]){RegexEscape(name)}$";
    }

    /// Back to a name or path for a caption; null = not our pattern.
    public static string? ProcessDisplay(string pattern)
    {
        foreach (var shape in new[] { FolderPattern, NamePattern, PathPattern }) { var m = shape.Match(pattern); if (m.Success) return Unescape(m.Groups[1].Value); }
        return null;
    }

    public static void ParsePrograms(string text, JsonObject fields) { foreach (var v in Lines(text)) Add(fields, "process_path_regex", ProcessPattern(v)); }

    static JsonObject ActionOf(string target) => target == Block ? new JsonObject { ["action"] = "reject" } : new JsonObject { ["action"] = "route", ["outbound"] = target };
    /// Does the outbound lead into the tunnel: everything except "direct" and "block".
    public static bool RoutesThroughTunnel(string target) => target != "direct" && target != Block;

    /// The condition "the destination is not Russian" for the logical AND.
    public static JsonObject RussianExclusion(ISet<string> ruleSets)
    {
        var exclusion = new JsonObject(); var present = RussianRuleSets.Where(ruleSets.Contains).ToList();
        if (present.Count > 0) exclusion["rule_set"] = new JsonArray(present.Select(p => (JsonNode?)p).ToArray());
        exclusion["domain_suffix"] = new JsonArray(RussianDomainSuffixes.Select(p => (JsonNode?)p).ToArray()); exclusion["invert"] = true; return exclusion;
    }

    /// A rule from the three text fields; `Rule` is null if nothing is given or there are errors. `exceptRussian` works only for an exit into the tunnel.
    public static ParsedRule Build(string target, string sites, string ips, string programs, ISet<string> ruleSets, bool exceptRussian = false)
    {
        var errors = new List<string>(); var address = new JsonObject(); ParseSites(sites, ruleSets, address, errors); ParseIps(ips, ruleSets, address, errors);
        var process = new JsonObject(); ParsePrograms(programs, process);
        if (address.Count == 0 && process.Count == 0) errors.Add("Укажите хотя бы один сайт, IP-адрес или программу.");
        if (errors.Count > 0) return new ParsedRule(null, errors);
        JsonObject matcher = address.Count > 0 && process.Count > 0 ? new JsonObject { ["type"] = "logical", ["mode"] = "or", ["rules"] = new JsonArray(address.DeepClone(), process.DeepClone()) } : (JsonObject)(address.Count > 0 ? address : process).DeepClone();
        var summary = Summary(address, process); JsonObject rule;
        if (exceptRussian && RoutesThroughTunnel(target))
        {
            rule = new JsonObject { ["type"] = "logical", ["mode"] = "and", ["rules"] = new JsonArray(matcher, RussianExclusion(ruleSets)) }; foreach (var (k, v) in ActionOf(target)) rule[k] = v?.DeepClone(); summary += ", кроме российских сайтов";
        }
        else { rule = matcher; foreach (var (k, v) in ActionOf(target)) rule[k] = v?.DeepClone(); }
        return new ParsedRule(rule, errors, summary);
    }

    /// Punycode back to letters for a caption: `xn--p1ai` → `рф`.
    public static string DisplayDomain(string domain) { try { return new System.Globalization.IdnMapping().GetUnicode(domain); } catch (ArgumentException) { return domain; } }

    static string Summary(JsonObject address, JsonObject process)
    {
        var parts = new List<string>();
        var suffixes = (address["domain_suffix"] as JsonArray ?? new JsonArray()).Select(x => DisplayDomain(x!.ToString())).ToList();
        if (suffixes.Count > 0) parts.Add(string.Join(", ", suffixes.Take(3)) + (suffixes.Count > 3 ? $" +{suffixes.Count - 3}" : "") + " и поддомены");
        foreach (var key in new[] { "domain", "domain_keyword", "domain_regex", "rule_set", "ip_cidr", "process_path_regex" })
        {
            var arr = (address[key] ?? process[key]) as JsonArray; var values = arr?.Select(x => x!.ToString()).ToList() ?? new();
            if (key == "domain") values = values.Select(DisplayDomain).ToList(); else if (key == "process_path_regex") values = values.Select(v => ProcessDisplay(v) ?? v).ToList();
            if (values.Count > 0) parts.Add(string.Join(", ", values.Take(3)) + (values.Count > 3 ? $" +{values.Count - 3}" : ""));
        }
        if (address["ip_is_private"] is JsonValue p && p.TryGetValue<bool>(out var b) && b) parts.Add("локальные адреса");
        return string.Join(" или ", parts);
    }

    static bool Leading(JsonNode? rule) => rule is JsonObject o && (ServiceActions.Contains(o["action"]?.ToString() ?? "") || o["action"]?.ToString() == "reject" || o["outbound"]?.ToString() == "block");

    /// Where a new rule goes: after the service and protective rules at the start. Rules are checked top-down to the first match, so a user's rule must stand above the stock ones; but not above
    /// `sniff` (without it the core does not know the domain) and not above blocks like DoT on 853 and IP-check services: they protect rather than route.
    public static int InsertIndex(JsonArray rules) { int i = 0; foreach (var r in rules) { if (!Leading(r)) break; i++; } return i; }
}
