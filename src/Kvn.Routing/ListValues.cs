using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
namespace Kvn.Routing;

/// Input of lists in rule forms: separators and the reduction of values to what the core sees (port of `singbox_config/list_values.py`). "2ip.ru, 2ip.io" typed on one line is two
/// domains, not one domain with a comma (the core would find neither). For fields where a comma and a space are never part of a value, they separate values; for regular
/// expressions, paths and program names the separator is only the line break ("{2,3}", "Яндекс Музыка.exe"). Domains are reduced to what the core sees (SNI/Host): no scheme,
/// path or port, lower case, IDN as punycode. A leading dot in `domain_suffix` is kept: ".example.com" means "subdomains only".
public static class ListValues
{
    public static readonly HashSet<string> DomainFields = new() { "domain", "domain_suffix" }, KeywordFields = new() { "domain_keyword" }, IpFields = new() { "ip_cidr", "source_ip_cidr" }, PortFields = new() { "port", "source_port", "port_range", "source_port_range" };
    /// Every field whose values are split on commas and spaces (`TOKEN_FIELDS`).
    public static IEnumerable<string> TokenFields => DomainFields.Concat(KeywordFields).Concat(IpFields).Concat(PortFields).Distinct();
    public static bool IsTokenField(string field) => DomainFields.Contains(field) || KeywordFields.Contains(field) || IpFields.Contains(field) || PortFields.Contains(field);
    static readonly Regex TokenSplit = new(@"[\s,;]+", RegexOptions.Compiled);
    const string Label = "[a-z0-9_](?:[a-z0-9_-]{0,61}[a-z0-9_])?";
    public static readonly Regex DomainRe = new($"^(?=.{{1,253}}$){Label}(?:\\.{Label})*$", RegexOptions.Compiled), PortRangeRe = new(@"^\d{0,5}:\d{0,5}$", RegexOptions.Compiled);
    static readonly Regex Scheme = new("^[a-z][a-z0-9+.-]*://", RegexOptions.Compiled), PathSplit = new("[/?#]", RegexOptions.Compiled);

    /// Values from the editor text: lines, and for "token" fields also commas, semicolons and spaces.
    public static List<string> SplitValues(string field, string text)
    {
        var values = new List<string>();
        foreach (var line in Kvn.Import.LinkParser.SplitLines(text)) foreach (var part in IsTokenField(field) ? TokenSplit.Split(line) : new[] { line }) if (part.Trim().Length > 0) values.Add(part.Trim());
        return values;
    }

    /// `https://Пример.рф:443/x` → `xn--e1afmkfd.xn--p1ai` (the leading dot only on request).
    public static string NormalizeDomain(string value, bool keepLeadingDot = false)
    {
        var text = value.Trim().ToLowerInvariant(); text = Scheme.Replace(text, "");
        text = PathSplit.Split(text, 2)[0]; text = text[(text.LastIndexOf('@') + 1)..];
        if (text.Count(c => c == ':') == 1) text = text[..text.IndexOf(':')];
        if (text.StartsWith("*.")) text = keepLeadingDot ? text[1..] : text[2..];
        bool leading = keepLeadingDot && text.StartsWith('.'); text = text.Trim('.');
        // Python's `encode("idna")` is IDNA 2003 (nameprep): NFKC, "ß" becomes "ss", final sigma "σ", invisible joiners and soft hyphens vanish; .NET's mapping keeps "ß" (UTS 46 non-transitional).
        var prepared = text.Normalize(System.Text.NormalizationForm.FormKC).Replace("ß", "ss").Replace('ς', 'σ').Replace("\u200c", "").Replace("\u200d", "").Replace("\u00ad", "");
        try { text = new IdnMapping { AllowUnassigned = true, UseStd3AsciiRules = false }.GetAscii(prepared); } catch (ArgumentException) { }
        return (leading ? "." : "") + text;
    }

    /// (the value for the config, the problem or an empty string)
    public static (string Value, string Problem) NormalizeValue(string field, string value)
    {
        if (DomainFields.Contains(field))
        {
            var domain = NormalizeDomain(value, keepLeadingDot: field == "domain_suffix");
            return DomainRe.IsMatch(domain.TrimStart('.')) ? (domain, "") : (value, $"Не похоже на домен: {value}");
        }
        if (KeywordFields.Contains(field)) return (value.ToLowerInvariant(), "");
        if (IpFields.Contains(field)) return TryNetwork(value) ? (value, "") : (value, $"Не похоже на IP-адрес или подсеть: {value}");
        if (field is "port_range" or "source_port_range" && !PortRangeRe.IsMatch(value)) return (value, $"Диапазон портов пишется как 1000:2000: {value}");
        return (value, "");
    }

    /// `ipaddress.ip_network(value, strict=False)` accepted?
    public static bool TryNetwork(string value) => Cidr.TryParse(value, out _);

    /// All the values of a field and the list of problems (empty = can be saved).
    public static (List<string> Values, List<string> Problems) ParseList(string field, string text)
    {
        var values = new List<string>(); var problems = new List<string>();
        foreach (var raw in SplitValues(field, text)) { var (v, p) = NormalizeValue(field, raw); if (p.Length > 0) problems.Add(p); else if (!values.Contains(v)) values.Add(v); }
        return (values, problems);
    }

    /// Problems of already stored values (for example "2ip.ru, 2ip.io" in one string).
    public static List<string> ValueProblems(string field, IEnumerable<object?> values)
    {
        var problems = new List<string>();
        foreach (var value in values)
        {
            if (value is not string s || !IsTokenField(field)) continue;
            if (SplitValues(field, s).Count > 1) { problems.Add($"«{s}» — это несколько значений в одном: разделите их по строкам"); continue; }
            var (_, p) = NormalizeValue(field, s); if (p.Length > 0) problems.Add(p);
        }
        return problems;
    }
}

/// An IPv4/IPv6 network as `ipaddress.ip_network(text, strict=False)` reads it: an address, or an address with a prefix length (host bits allowed).
public readonly record struct Cidr(IPAddress Address, int Prefix)
{
    public int Version => Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 4 : 6;
    public int MaxPrefix => Version == 4 ? 32 : 128;
    public static bool TryParse(string text, out Cidr network)
    {
        network = default; text = text.Trim(); if (text.Length == 0) return false; var parts = text.Split('/'); if (parts.Length > 2) return false;
        if (!IPAddress.TryParse(parts[0], out var ip) || parts[0].Contains('%')) return false;
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && parts[0].Count(c => c == '.') != 3) return false;   // Python accepts only the four-part form
        int max = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128; int prefix = max;
        if (parts.Length == 2) { if (parts[1].Length == 0 || !parts[1].All(char.IsAsciiDigit) || !int.TryParse(parts[1], out prefix) || prefix > max) return false; }
        network = new Cidr(Mask(ip, prefix), prefix); return true;
    }
    static IPAddress Mask(IPAddress ip, int prefix)
    {
        var bytes = ip.GetAddressBytes();
        for (int i = 0; i < bytes.Length; i++) { int bits = Math.Clamp(prefix - i * 8, 0, 8); bytes[i] = (byte)(bytes[i] & (bits == 0 ? 0 : 0xFF << (8 - bits))); }
        return new IPAddress(bytes);
    }
    /// `str(ip_network)`: a single address is printed with its full prefix (`1.2.3.4/32`).
    public override string ToString() => $"{Address}/{Prefix}";
    /// The last address of the network (`broadcast_address`).
    public IPAddress Last { get { var bytes = Address.GetAddressBytes(); for (int i = 0; i < bytes.Length; i++) { int bits = Math.Clamp(Prefix - i * 8, 0, 8); bytes[i] = (byte)(bytes[i] | (bits == 8 ? 0 : 0xFF >> bits)); } return new IPAddress(bytes); } }
    public bool Contains(Cidr other) => Version == other.Version && Prefix <= other.Prefix && Mask(other.Address, Prefix).Equals(Address);
}
