namespace Kvn.Services.Editor;

/// A place in the text: line and column, both from zero.
public readonly record struct TextPos(int Line, int Col) : IComparable<TextPos>
{
    public int CompareTo(TextPos o) => Line != o.Line ? Line.CompareTo(o.Line) : Col.CompareTo(o.Col);
    public static bool operator <(TextPos a, TextPos b) => a.CompareTo(b) < 0; public static bool operator >(TextPos a, TextPos b) => a.CompareTo(b) > 0;
    public static bool operator <=(TextPos a, TextPos b) => a.CompareTo(b) <= 0; public static bool operator >=(TextPos a, TextPos b) => a.CompareTo(b) >= 0;
    public static TextPos Min(TextPos a, TextPos b) => a <= b ? a : b; public static TextPos Max(TextPos a, TextPos b) => a >= b ? a : b;
}

/// The text of the editor as a list of lines (line breaks are always `\n` inside; the caller converts on save). Insert and delete work on ranges; everything above the buffer (caret, undo, colours) reads lines by index, which is why a file of a hundred thousand
/// lines opens at once and an edit touches one list entry.
public sealed class TextBuffer
{
    readonly List<string> _lines = new() { "" };
    public int LineCount => _lines.Count;
    public string Line(int i) => _lines[i];
    public string Text => string.Join("\n", _lines);
    /// (first changed line, last changed line after the change)
    public event Action<int, int>? Changed;

    public static TextBuffer From(string text) { var b = new TextBuffer(); b._lines.Clear(); b._lines.AddRange((text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')); return b; }

    public TextPos Clamp(TextPos p) { int l = Math.Clamp(p.Line, 0, _lines.Count - 1); return new TextPos(l, Math.Clamp(p.Col, 0, _lines[l].Length)); }
    public TextPos End => new(_lines.Count - 1, _lines[^1].Length);

    public string Slice(TextPos a, TextPos b)
    {
        a = Clamp(a); b = Clamp(b); if (a > b) (a, b) = (b, a);
        if (a.Line == b.Line) return _lines[a.Line][a.Col..b.Col];
        var sb = new System.Text.StringBuilder(); sb.Append(_lines[a.Line][a.Col..]);
        for (int i = a.Line + 1; i < b.Line; i++) sb.Append('\n').Append(_lines[i]);
        return sb.Append('\n').Append(_lines[b.Line][..b.Col]).ToString();
    }

    /// Puts `text` at `at` and returns the place right after it.
    public TextPos Insert(TextPos at, string text)
    {
        at = Clamp(at); var parts = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'); var head = _lines[at.Line][..at.Col]; var tail = _lines[at.Line][at.Col..]; TextPos end;
        if (parts.Length == 1) { _lines[at.Line] = head + parts[0] + tail; end = new TextPos(at.Line, at.Col + parts[0].Length); }
        else
        {
            _lines[at.Line] = head + parts[0]; _lines.InsertRange(at.Line + 1, parts.Skip(1).Take(parts.Length - 2)); _lines.Insert(at.Line + parts.Length - 1, parts[^1] + tail);
            end = new TextPos(at.Line + parts.Length - 1, parts[^1].Length);
        }
        Changed?.Invoke(at.Line, end.Line); return end;
    }

    /// Removes the range and returns what was there.
    public string Delete(TextPos a, TextPos b)
    {
        a = Clamp(a); b = Clamp(b); if (a > b) (a, b) = (b, a); var removed = Slice(a, b); if (a == b) return removed;
        _lines[a.Line] = _lines[a.Line][..a.Col] + _lines[b.Line][b.Col..]; if (b.Line > a.Line) _lines.RemoveRange(a.Line + 1, b.Line - a.Line);
        Changed?.Invoke(a.Line, a.Line); return removed;
    }
}
