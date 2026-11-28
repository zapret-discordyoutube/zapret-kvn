namespace Kvn.Services;

public enum MdKind { Heading, Bullet, Paragraph }
public enum MdStyle { Plain, Bold, Italic, Code }
public sealed record MdSpan(string Text, MdStyle Style);
/// One block of a release note: a heading (`Level` 1-6), a list item or a paragraph, as styled spans.
public sealed record MdBlock(MdKind Kind, int Level, IReadOnlyList<MdSpan> Spans)
{
    public string PlainText => string.Concat(Spans.Select(s => s.Text));
}

/// The small part of Markdown the release notes use: `#` headings, `-`/`*` lists, paragraphs, `**bold**`, `*italic*` and `` `code` ``. Pure and tested on the real notes of the releases; the screen only draws what it returns.
public static class MarkdownLite
{
    public static IReadOnlyList<MdBlock> Parse(string text)
    {
        var blocks = new List<MdBlock>(); var para = new List<string>();
        void FlushPara() { if (para.Count == 0) return; blocks.Add(new MdBlock(MdKind.Paragraph, 0, Spans(string.Join(" ", para)))); para.Clear(); }
        string? bullet = null;
        void FlushBullet() { if (bullet is null) return; blocks.Add(new MdBlock(MdKind.Bullet, 0, Spans(bullet))); bullet = null; }
        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.TrimEnd(); var trimmed = line.TrimStart();
            if (trimmed.Length == 0) { FlushPara(); FlushBullet(); continue; }
            int hashes = 0; while (hashes < trimmed.Length && trimmed[hashes] == '#') hashes++;
            if (hashes is >= 1 and <= 6 && trimmed.Length > hashes && trimmed[hashes] == ' ') { FlushPara(); FlushBullet(); blocks.Add(new MdBlock(MdKind.Heading, hashes, Spans(trimmed[(hashes + 1)..].Trim()))); continue; }
            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("• ")) { FlushPara(); FlushBullet(); bullet = trimmed[2..].Trim(); continue; }
            if (bullet is not null && char.IsWhiteSpace(line[0])) { bullet += " " + trimmed; continue; }   // the next line of a list item
            FlushBullet(); para.Add(trimmed);
        }
        FlushPara(); FlushBullet(); return blocks;
    }

    /// `**bold**`, `*italic*` and `` `code` ``; a marker without its pair stays as it was written.
    public static IReadOnlyList<MdSpan> Spans(string s)
    {
        var spans = new List<MdSpan>(); var plain = new System.Text.StringBuilder(); int i = 0;
        void Flush() { if (plain.Length > 0) { spans.Add(new MdSpan(plain.ToString(), MdStyle.Plain)); plain.Clear(); } }
        while (i < s.Length)
        {
            if (s[i] == '`') { int e = s.IndexOf('`', i + 1); if (e > i + 1) { Flush(); spans.Add(new MdSpan(s[(i + 1)..e], MdStyle.Code)); i = e + 1; continue; } }
            else if (s[i] == '*' && i + 1 < s.Length && s[i + 1] == '*') { int e = s.IndexOf("**", i + 2, StringComparison.Ordinal); if (e > i + 2) { Flush(); foreach (var inner in Spans(s[(i + 2)..e])) spans.Add(inner.Style == MdStyle.Plain ? inner with { Style = MdStyle.Bold } : inner); i = e + 2; continue; }   // `code` inside bold stays code }
            else if (s[i] == '*' && i + 1 < s.Length && s[i + 1] != ' ') { int e = s.IndexOf('*', i + 1); if (e > i + 1 && s[e - 1] != ' ') { Flush(); foreach (var inner in Spans(s[(i + 1)..e])) spans.Add(inner.Style == MdStyle.Plain ? inner with { Style = MdStyle.Italic } : inner); i = e + 1; continue; } }
            plain.Append(s[i]); i++;
        }
        Flush(); return spans;
    }
}
