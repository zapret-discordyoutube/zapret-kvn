using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Masking;

/// WireGuard / AmneziaWG masking: I-packet chains, the DNS-like I1, junk validation, emission. Limits come from the core we ship (amneziawg-go: tags b t r rc rd; no `<c>`). Port of `masking/wireguard.py`.
public static class WireGuardRules
{
    public static readonly string[] SignatureKeys = { "i1", "i2", "i3", "i4", "i5" };
    public const int MaxPacketBytes = 1400, MaxJunkCount = 128;
    const int TimestampBytes = 4;
    public static readonly string[] DnsDomains = { "yandex.ru", "vk.com", "mail.ru", "ozon.ru", "avito.ru", "gosuslugi.ru" };
    const string DnsHeaderAfterId = "0100" + "0001" + "0000" + "0000" + "0000", DnsQtypeAClassIn = "0001" + "0001";
    static readonly Regex Label = new("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.Compiled), Hex = new("^[0-9a-fA-F]+$", RegexOptions.Compiled);

    /// (packet bytes, null) for a valid chain, (null, reason) otherwise.
    public static (int? Size, string? Reason) ValidateChain(string chain)
    {
        int cursor = 0, size = 0, tags = 0;
        while (cursor < chain.Length)
        {
            if (char.IsWhiteSpace(chain[cursor])) { cursor++; continue; }
            if (chain[cursor] != '<') return (null, "Текст вне тегов: допускаются только теги вида <b 0x…>, <r 16>.");
            int end = chain.IndexOf('>', cursor + 1);
            if (end < 0) return (null, "Нет закрывающего символа «>».");
            var parts = chain[(cursor + 1)..end].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts.Length > 2) return (null, "Пустой или неверный тег.");
            string tag = parts[0]; string? argument = parts.Length > 1 ? parts[1] : null;
            if (tag == "b")
            {
                var hex = argument is not null && argument.StartsWith("0x", StringComparison.Ordinal) ? argument[2..] : argument ?? "";
                if (hex.Length == 0 || hex.Length % 2 != 0 || !Hex.IsMatch(hex)) return (null, "Тег <b> должен содержать байты в hex, например <b 0x0100>.");
                size += hex.Length / 2;
            }
            else if (tag is "r" or "rc" or "rd")
            {
                if (argument is null || !argument.All(char.IsAsciiDigit) || !int.TryParse(argument, out var n) || n < 1 || n > MaxPacketBytes) return (null, $"Тег <{tag}> ждёт размер от 1 до {MaxPacketBytes} байт.");
                size += n;
            }
            else if (tag == "t") { if (argument is not null) return (null, "Тег <t> не принимает аргумент."); size += TimestampBytes; }
            else if (tag == "c") return (null, $"Тег <{tag}> не поддерживается ядром AmneziaWG: подключение не запустится.");
            else return (null, $"Неизвестный тег <{tag}>. Допустимы: <b>, <t>, <r>, <rc>, <rd>.");
            if (size > MaxPacketBytes) return (null, $"Пакет больше {MaxPacketBytes} байт: его раздробит IP, а это заметно.");
            tags++; cursor = end + 1;
        }
        return tags == 0 ? (null, "Нет ни одного тега.") : (size, null);
    }

    /// I1 shaped like a DNS query; `<r 2>` = a fresh random transaction id per packet.
    public static string? DnsChain(string domain)
    {
        var name = domain.Trim().TrimEnd('.').ToLowerInvariant(); var labels = name.Split('.');
        if (name.Length == 0 || name.Length > 253 || labels.Length < 2 || labels.Any(l => !Label.IsMatch(l))) return null;
        var qname = new StringBuilder(); foreach (var l in labels) qname.Append(l.Length.ToString("x2")).Append(Convert.ToHexString(Encoding.ASCII.GetBytes(l)).ToLowerInvariant());
        return $"<r 2><b 0x{DnsHeaderAfterId}{qname}00{DnsQtypeAClassIn}>";
    }

    public static List<Problem> Validate(WireGuardMasking m)
    {
        var problems = new List<Problem>();
        if (m.HasJunk && (m.Jc is null || m.Jmin is null || m.Jmax is null)) problems.Add(new("jc", "Мусорные пакеты задаются тремя числами сразу: Jc, Jmin и Jmax."));
        if (m.Jc is { } jc && (jc < 0 || jc > MaxJunkCount)) problems.Add(new("jc", $"Число мусорных пакетов: от 0 до {MaxJunkCount}."));
        foreach (var (name, value) in new[] { ("jmin", m.Jmin), ("jmax", m.Jmax) })
            if (value is { } v && (v < 0 || v > MaxPacketBytes)) problems.Add(new(name, $"Размер мусорного пакета: от 0 до {MaxPacketBytes} байт."));
        if (m.Jmin is { } a && m.Jmax is { } b && a > b) problems.Add(new("jmin", "Jmin не может быть больше Jmax."));
        if ((m.Jc ?? 0) > 0 && (m.Jmax ?? 0) == 0) problems.Add(new("jmax", "При мусорных пакетах нужен Jmax больше 0, иначе пакеты пустые."));
        foreach (var (key, chain) in m.Signatures)
        {
            if (!SignatureKeys.Contains(key)) problems.Add(new(key, $"Неизвестное поле {key}: допустимы I1-I5."));
            else if (chain.Trim().Length > 0) { var (_, reason) = ValidateChain(chain); if (reason is not null) problems.Add(new(key, $"{key.ToUpperInvariant()}: {reason}")); }
        }
        return problems;
    }

    /// The endpoint's `amnezia` object with junk and I1-I5 set; every other key kept as imported.
    public static JsonObject ApplyTo(JsonObject? current, WireGuardMasking m)
    {
        var result = current is null ? new JsonObject() : (JsonObject)current.DeepClone();
        foreach (var (key, value) in new[] { ("jc", m.Jc), ("jmin", m.Jmin), ("jmax", m.Jmax) }) if (value is { } v) result[key] = v;
        foreach (var key in SignatureKeys) if (m.Signatures.TryGetValue(key, out var chain) && chain.Trim().Length > 0) result[key] = chain.Trim();
        return result;
    }
}
