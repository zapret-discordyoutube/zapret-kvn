using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Routing;

public sealed record MaybeRule(int Index, string Reason);
/// `Target` = the outbound tag, `reject` for a block; `RuleIndex` = the rule that fired (from zero), null = none, it went to `final`.
public sealed record RouteVerdict(string Host, string Target, int? RuleIndex, IReadOnlyList<MaybeRule> Maybe, IReadOnlyList<string> Ips, IReadOnlyList<string> Notes);

/// "Check a site": which rule of `route.rules` fires for a site and where the traffic goes (port of `singbox_config/route_explain.py`). It repeats the core's order without starting the core:
/// rules top-down to the first match, `sniff`/`resolve`/`route-options` do not stop the walk, `hijack-dns` catches only DNS, otherwise `route.final`. The query is an ordinary browser visit:
/// TCP, port 443, protocol TLS, the program unknown. A condition that does not depend on the query (program, inbound, source…) gives "may fire": such a rule is noted and the walk goes on.
/// IP conditions the core checks against the destination address. In TUN it is in the packet itself, in proxy mode a browser passes only the name: the IP appears after a `resolve` rule.
/// Rule sets are checked by the caller through `matchSet` (in practice `sing-box rule-set match`); null = cannot know (for example a set by URL).
public static class RouteExplain
{
    public delegate bool? SetMatcher(JsonObject definition, string domainOrIp);
    static readonly string[] AddressKeys = { "domain", "domain_suffix", "domain_keyword", "domain_regex", "ip_cidr", "ip_is_private", "rule_set" };
    static readonly HashSet<string> KnownKeys = new(AddressKeys.Concat(new[] { "port", "port_range", "network", "protocol" }));
    static readonly HashSet<string> ActionKeys = new()
    {
        "action", "outbound", "method", "no_drop", "invert", "type", "mode", "rules", "sniffer", "timeout", "server", "strategy", "disable_cache", "rewrite_ttl", "client_subnet", "override_address", "override_port", "network_strategy", "network_type",
        "fallback_network_type", "fallback_delay", "udp_disable_domain_unmapping", "udp_connect", "udp_timeout", "tls_fragment", "tls_record_fragment", "tls_fragment_fallback_delay", "rule_set_ip_cidr_match_source", "rule_set_ip_cidr_accept_empty",
    };
    static readonly HashSet<string> NonFinal = new() { "sniff", "resolve", "route-options", "hijack-dns" };
    const string WebNetwork = "tcp", WebProtocol = "tls"; const int WebPort = 443;

    sealed class Query
    {
        readonly Func<string, IReadOnlyList<string>>? _resolve; readonly bool _tun;
        public IPAddress? IpLiteral; public string Domain, Host; public List<string>? Ips; public bool IpKnown, DomainKnown;
        public Query(string host, bool tun, Func<string, IReadOnlyList<string>>? resolve)
        {
            _resolve = resolve; _tun = tun; IPAddress.TryParse(host.Trim('[', ']'), out IpLiteral);
            Domain = IpLiteral is not null ? "" : SimpleRule.NormalizeDomain(host); Host = IpLiteral?.ToString() ?? Domain; Ips = IpLiteral is not null ? new() { Host } : null;
            IpKnown = IpLiteral is not null; DomainKnown = !tun || IpLiteral is not null; if (tun && IpLiteral is null) Resolve();
        }
        void Resolve() { IpKnown = true; if (Ips is null) { try { Ips = (_resolve?.Invoke(Domain) ?? Array.Empty<string>()).Distinct().ToList(); } catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException) { Ips = new(); } } }
        public void AfterResolveAction() { if (!IpKnown) Resolve(); }
    }

    static bool? TriAny(IEnumerable<bool?> values) { bool unknown = false; foreach (var v in values) { if (v == true) return true; if (v is null) unknown = true; } return unknown ? null : false; }
    static bool? TriAll(IEnumerable<bool?> values) { bool unknown = false; foreach (var v in values) { if (v == false) return false; if (v is null) unknown = true; } return unknown ? null : true; }
    static bool SuffixMatch(string domain, string suffix) { suffix = suffix.ToLowerInvariant(); return suffix.StartsWith('.') ? domain.EndsWith(suffix) : domain == suffix || domain.EndsWith("." + suffix); }
    static bool IsPrivate(string ip) { var a = IPAddress.Parse(ip); return Cidr.TryParse(ip, out var n) && (a.Equals(IPAddress.Loopback) || IPAddress.IsLoopback(a) || TunBypass.IsExcludable(n) is { } why && (why.StartsWith("служебный") || why.StartsWith("локальная"))); }
    static bool InCidrs(string ip, IEnumerable<JsonNode?> cidrs)
    {
        if (!Cidr.TryParse(ip, out var address)) return false;
        foreach (var c in cidrs) if (Cidr.TryParse(c?.ToString() ?? "", out var net) && net.Contains(address)) return true;
        return false;
    }

    sealed class Evaluator
    {
        readonly Dictionary<string, JsonObject> _sets = new(); readonly Query _q; readonly SetMatcher _match;
        public Evaluator(JsonObject document, Query query, SetMatcher match)
        {
            _q = query; _match = match; foreach (var item in (document["route"] as JsonObject)?["rule_set"] as JsonArray ?? new JsonArray()) if (item is JsonObject o && o["tag"]?.ToString() is { } tag) _sets[tag] = o;
        }
        /// Known destination IPs; null = the core would know, but we could not find out.
        List<string>? IpValues() { if (!_q.IpKnown) return new(); if ((_q.Ips is null || _q.Ips.Count == 0) && _q.IpLiteral is null) return null; return _q.Ips ?? new(); }
        bool? Set(string tag)
        {
            if (!_sets.TryGetValue(tag, out var definition)) return false; var results = new List<bool?>();
            if (_q.Domain.Length > 0 && _q.DomainKnown) results.Add(_match(definition, _q.Domain));
            var ips = IpValues(); if (ips is null) results.Add(null); else results.AddRange(ips.Select(ip => _match(definition, ip)));
            return TriAny(results);
        }
        bool? Address(JsonObject rule)
        {
            var domain = _q.DomainKnown ? _q.Domain : ""; var results = new List<bool?>();
            foreach (var v in Catalog.AsList(rule["domain"])) results.Add(domain.Length > 0 && domain == (v?.ToString() ?? "").ToLowerInvariant());
            foreach (var v in Catalog.AsList(rule["domain_suffix"])) results.Add(domain.Length > 0 && SuffixMatch(domain, v?.ToString() ?? ""));
            foreach (var v in Catalog.AsList(rule["domain_keyword"])) results.Add(domain.Length > 0 && domain.Contains((v?.ToString() ?? "").ToLowerInvariant()));
            foreach (var v in Catalog.AsList(rule["domain_regex"])) { try { results.Add(domain.Length > 0 && Regex.IsMatch(domain, v?.ToString() ?? "")); } catch (ArgumentException) { results.Add(null); } }
            var ips = IpValues();
            if (rule.ContainsKey("ip_cidr")) results.Add(ips is null ? null : ips.Any(ip => InCidrs(ip, Catalog.AsList(rule["ip_cidr"]))));
            if (rule["ip_is_private"] is JsonValue p && p.TryGetValue<bool>(out var priv) && priv) results.Add(ips is null ? null : ips.Any(IsPrivate));
            foreach (var tag in Catalog.AsList(rule["rule_set"])) results.Add(Set(tag?.ToString() ?? ""));
            return TriAny(results);
        }
        static bool? Port(JsonObject rule)
        {
            var results = new List<bool?>();
            foreach (var v in Catalog.AsList(rule["port"])) { var s = v?.ToString() ?? ""; if (s.Length > 0 && s.All(char.IsAsciiDigit)) results.Add(WebPort == int.Parse(s)); }
            foreach (var v in Catalog.AsList(rule["port_range"]))
            {
                var parts = (v?.ToString() ?? "").Split(':', 2); var low = parts[0]; var high = parts.Length > 1 ? parts[1] : "";
                if (int.TryParse(low.Length > 0 ? low : "0", out var lo) && int.TryParse(high.Length > 0 ? high : "65535", out var hi)) results.Add(lo <= WebPort && WebPort <= hi); else results.Add(null);
            }
            return TriAny(results);
        }
        (bool? Result, string Reason) Default(JsonObject rule)
        {
            var groups = new List<bool?>();
            if (AddressKeys.Any(rule.ContainsKey)) groups.Add(Address(rule)); if (rule.ContainsKey("port") || rule.ContainsKey("port_range")) groups.Add(Port(rule));
            if (rule.ContainsKey("network")) groups.Add(Catalog.AsList(rule["network"]).Select(x => x?.ToString()).Contains(WebNetwork)); if (rule.ContainsKey("protocol")) groups.Add(Catalog.AsList(rule["protocol"]).Select(x => x?.ToString()).Contains(WebProtocol));
            var unknown = rule.Select(kv => kv.Key).Where(k => !KnownKeys.Contains(k) && !ActionKeys.Contains(k)).ToList(); var result = TriAll(groups); var reason = "";
            if (unknown.Count > 0 && result != false) { result = null; reason = "зависит от: " + string.Join(", ", unknown.Select(k => Catalog.FieldLabel(k).ToLowerInvariant())); }
            else if (result is null) reason = "зависит от IP-адреса сайта или набора, который нельзя проверить";
            if (rule["invert"] is JsonValue inv && inv.TryGetValue<bool>(out var i) && i && result is not null) result = !result;
            return (result, reason);
        }
        public (bool? Result, string Reason) Evaluate(JsonObject rule)
        {
            if (rule["type"]?.ToString() == "logical")
            {
                var parts = (rule["rules"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(Evaluate).ToList(); var values = parts.Select(p => p.Result);
                var result = rule["mode"]?.ToString() == "and" ? TriAll(values) : TriAny(values); var reason = parts.Where(p => p.Result is null && p.Reason.Length > 0).Select(p => p.Reason).FirstOrDefault() ?? "";
                if (rule["invert"] is JsonValue inv && inv.TryGetValue<bool>(out var i) && i && result is not null) result = !result; return (result, reason);
            }
            return Default(rule);
        }
    }

    static string Final(JsonObject document)
    {
        if ((document["route"] as JsonObject)?["final"]?.ToString() is { Length: > 0 } f) return f;
        foreach (var item in document["outbounds"] as JsonArray ?? new JsonArray()) if (item is JsonObject o && o["tag"]?.ToString() is { Length: > 0 } t) return t;
        return "direct";
    }

    /// The first rule that fires for a visit to `host` and where the traffic goes.
    public static RouteVerdict Explain(JsonObject document, string host, bool tun, SetMatcher matchSet, Func<string, IReadOnlyList<string>>? resolve = null)
    {
        var query = new Query(host, tun, resolve); var evaluator = new Evaluator(document, query, matchSet); var rules = (document["route"] as JsonObject)?["rules"] as JsonArray ?? new JsonArray();
        var maybe = new List<MaybeRule>(); var notes = new List<string>();
        for (int index = 0; index < rules.Count; index++)
        {
            if (rules[index] is not JsonObject rule) continue; var action = rule["action"]?.ToString() is { Length: > 0 } a ? a : "route"; if (action == "hijack-dns") continue;
            var (matched, reason) = evaluator.Evaluate(rule);
            if (action == "sniff") { if (matched != false) query.DomainKnown = true; continue; }
            if (action == "resolve") { if (matched != false) query.AfterResolveAction(); continue; }
            if (NonFinal.Contains(action)) continue;
            if (matched is null) { maybe.Add(new MaybeRule(index, reason)); continue; }
            if (matched == true) { var target = action == "reject" ? "reject" : (rule["outbound"]?.ToString() is { Length: > 0 } o ? o : Final(document)); return new RouteVerdict(query.Host, target, index, maybe, query.Ips ?? new(), notes); }
        }
        if (tun && query.Domain.Length > 0 && !query.DomainKnown) notes.Add("В начале правил нет «Определить протокол (sniff)» — в TUN ядро не узнает имя сайта.");
        return new RouteVerdict(query.Host, Final(document), null, maybe, query.Ips ?? new(), notes);
    }
}

/// The core's own answers about rule sets, cached for one check (port of `application/route_check.RuleSetMatcher`): `sing-box rule-set match -f <format> <file> <value>`; "match rules.[" in
/// the output means the value is in the set. A set by URL lives only in the core's cache: it cannot be asked (null = unknown). `-f` is always passed: without it the core reads the file as JSON
/// source and does not read a binary `.srs`. A relative path is from the core's folder, as at launch.
public sealed class RuleSetMatcher(string singBoxExe, string runtimeDirectory) : IDisposable
{
    const string MatchMark = "match rules.["; const int InlineVersion = 3;
    readonly Dictionary<(string, string), bool?> _cache = new(); readonly List<string> _inline = new();

    public static string[]? Command(string exe, JsonObject definition, string value, string? inlinePath = null)
    {
        var kind = definition["type"]?.ToString() is { Length: > 0 } k ? k : "inline";
        if (kind == "local")
        {
            var raw = definition["path"]?.ToString() ?? ""; if (raw.Length == 0) return null; var path = Path.IsPathRooted(raw) ? raw : Path.Combine(Path.GetDirectoryName(exe)!, raw);
            var fmt = definition["format"]?.ToString() is { Length: > 0 } f ? f : (path.EndsWith(".srs", StringComparison.OrdinalIgnoreCase) ? "binary" : "source");
            return new[] { exe, "rule-set", "match", "-f", fmt, path, value };
        }
        return kind == "inline" && inlinePath is not null ? new[] { exe, "rule-set", "match", "-f", "source", inlinePath, value } : null;
    }

    public bool? Match(JsonObject definition, string value)
    {
        var key = (definition["tag"]?.ToString() ?? "", value); if (_cache.TryGetValue(key, out var cached)) return cached;
        string? inline = null;
        if ((definition["type"]?.ToString() is { Length: > 0 } t ? t : "inline") == "inline")
        {
            Directory.CreateDirectory(runtimeDirectory); inline = Path.Combine(runtimeDirectory, $"route_check_{Guid.NewGuid():N}.json");
            File.WriteAllText(inline, new JsonObject { ["version"] = InlineVersion, ["rules"] = definition["rules"]?.DeepClone() ?? new JsonArray() }.ToJsonString(), new System.Text.UTF8Encoding(false)); _inline.Add(inline);
        }
        var command = Command(singBoxExe, definition, value, inline); bool? result = null;
        if (command is not null && (inline is not null || File.Exists(command[5])))
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(command[0]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(singBoxExe)! };
                foreach (var a in command.Skip(1)) psi.ArgumentList.Add(a);
                using var p = System.Diagnostics.Process.Start(psi)!; var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();   // Go println writes to stderr: both streams are read
                if (p.WaitForExit(15000) && p.ExitCode == 0) result = (o.Result + e.Result).Contains(MatchMark); else if (!p.HasExited) p.Kill(true);
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }   // the core did not start: no answer
        }
        _cache[key] = result; return result;
    }

    public void Dispose() { foreach (var p in _inline) { try { File.Delete(p); } catch (IOException) { } } }
}
