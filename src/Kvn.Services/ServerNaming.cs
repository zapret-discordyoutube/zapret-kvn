using System.Text.RegularExpressions;
namespace Kvn.Services;

/// What a server's own name says: which server it is, which variant of it, through which route. Port of `xray_fluent/profiles/server_naming.py` (owner decision 2026-11-27: "server" in a grouped
/// list means the provider's own naming, read from the name and never guessed from addresses); equal to it on the 1964 real names of the owner's state (`ServerNamingTests`). The protocol is NOT read
/// from the name: the node's own protocol is exact, a name is free text. Pure, no state.
public sealed record ServerName(string Flag, string Server, string Variant, string Via)
{
    /// Identity of the server for grouping: the case does not make two servers.
    public string Key => Server.ToLowerInvariant();
}

public static class ServerNaming
{
    /// The name as people read it: the flag at its start is taken off. Windows draws a flag emoji as two letters («FI»), so the flag is always a picture beside the name (owner 2026-12-25: «флаги нужны красивые»). A name that is only a flag stays.
    public static string WithoutFlag(string? name)
    {
        var text = (name ?? "").Trim(); if (text.Length < 4 || !Pair(text, 0) || !Pair(text, 2)) return text;
        var rest = text[4..].Trim(); return rest.Length > 0 ? rest : text;
        static bool Pair(string t, int at) => char.IsSurrogatePair(t, at) && char.ConvertToUtf32(t, at) is >= 0x1F1E6 and <= 0x1F1FF;
    }

    const RegexOptions O = RegexOptions.CultureInvariant;
    // a regional-indicator pair (a flag) or a black/white flag with an optional joiner sequence; astral characters are written as surrogate pairs
    static readonly Regex Flag = new(@"^(?:\uD83C[\uDDE6-\uDDFF]\uD83C[\uDDE6-\uDDFF]|\uD83C[\uDFF3\uDFF4]\uFE0F?(?:\u200D\S{1,3})?)", O);
    static readonly Regex LeadingNoise = new(@"^[\s\u200D\uFE0F\u2753\u2757\u2022\u00B7|:-]+", O);
    static readonly Regex Via = new(@"\s+через\s+\S+(?:\s+\S+)?$", O | RegexOptions.IgnoreCase);
    static readonly Regex Separator = new(@"\s+[·•]\s+|\s+[—–]\s+|\s+-\s+", O);
    static readonly Regex Counter = new(@"^(?<server>.*?\S)\s+(?<variant>\(?\d{1,3}\)?)$", O);
    static readonly Regex Technical = new(@"^(?<server>[A-Za-z0-9_.]+?)-(?<variant>tcp|udp|xhttp|grpc|ws|wss|reality|h2|hy2|quic)$", O | RegexOptions.IgnoreCase);
    static readonly Regex Address = new(@"^(?:awg|wg)-(?<server>[0-9A-Za-z.:\-]+?)(?::(?<port>\d{2,5}))?$", O | RegexOptions.IgnoreCase);

    public static ServerName Parse(string? name)
    {
        var whole = (name ?? "").Trim(); var text = whole; var flag = "";
        var f = Flag.Match(text); if (f.Success) { flag = f.Value; text = text[f.Length..]; }
        text = LeadingNoise.Replace(text, "").Trim();
        var via = ""; var v = Via.Match(text); if (v.Success) { via = v.Value.Trim(); text = text[..v.Index].TrimEnd(); }
        if (text.Length == 0) return new ServerName(flag, whole, "", via);
        var a = Address.Match(text); if (a.Success) return new ServerName(flag, a.Groups["server"].Value, a.Groups["port"].Success ? a.Groups["port"].Value : "", via);
        var parts = Separator.Split(text);
        if (parts.Length > 1) { var server = parts[0].Trim(); var variant = string.Join(" · ", parts.Skip(1).Select(p => p.Trim()).Where(p => p.Length > 0)); if (server.Length > 0) return new ServerName(flag, server, variant, via); }
        var t = Technical.Match(text); if (t.Success) return new ServerName(flag, t.Groups["server"].Value, t.Groups["variant"].Value.ToLowerInvariant(), via);
        var c = Counter.Match(text); if (c.Success) return new ServerName(flag, c.Groups["server"].Value, c.Groups["variant"].Value.Trim('(', ')'), via);
        return new ServerName(flag, text, "", via);
    }
}
