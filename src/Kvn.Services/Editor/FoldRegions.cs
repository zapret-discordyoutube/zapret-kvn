namespace Kvn.Services.Editor;

/// A block the editor can fold: `StartLine` stays visible (with a «…» after it when folded), lines `StartLine + 1 ..= EndLine` are hidden. Always at least one hidden line.
public readonly record struct FoldRegion(int StartLine, int EndLine);

/// Where the text can be folded, with no screen involved. Two shapes cover the languages of the editor: brackets (JSON: every `{`/`[` whose pair is on a later line, with strings skipped) and paragraphs (winws2 presets and address lists: runs of lines between blank lines).
public static class FoldRegions
{
    /// Every bracket pair that spans lines. The closing bracket's own line stays visible when it starts with the bracket (`}` or `},`), so a folded object reads `"x": {…` / `}`.
    public static IReadOnlyList<FoldRegion> Braces(TextBuffer buffer)
    {
        var regions = new List<FoldRegion>(); var open = new Stack<(char Bracket, int Line)>(); bool inString = false;
        for (int line = 0; line < buffer.LineCount; line++)
        {
            var text = buffer.Line(line);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inString) { if (c == '\\') i++; else if (c == '"') inString = false; continue; }   // a JSON string never runs over a line break; an unclosed one ends with the line
                if (c == '"') { inString = true; continue; }
                if (c is '{' or '[') open.Push((c, line));
                else if (c is '}' or ']' && open.Count > 0 && open.Peek().Bracket == (c == '}' ? '{' : '['))
                {
                    var (_, start) = open.Pop(); int end = text[..i].Trim().Length == 0 ? line - 1 : line;   // the closer opens its line: that line stays visible
                    if (end > start) regions.Add(new FoldRegion(start, end));
                }
            }
            inString = false;
        }
        regions.Sort((a, b) => a.StartLine != b.StartLine ? a.StartLine.CompareTo(b.StartLine) : b.EndLine.CompareTo(a.EndLine));
        return Distinct(regions);
    }

    /// Runs of two or more lines with text in them, between blank lines (a header comment and the options under it fold together).
    public static IReadOnlyList<FoldRegion> Paragraphs(TextBuffer buffer)
    {
        var regions = new List<FoldRegion>(); int start = -1;
        for (int line = 0; line <= buffer.LineCount; line++)
        {
            bool blank = line == buffer.LineCount || buffer.Line(line).Trim().Length == 0;
            if (!blank) { if (start < 0) start = line; continue; }
            if (start >= 0 && line - 1 > start) regions.Add(new FoldRegion(start, line - 1)); start = -1;
        }
        return regions;
    }

    /// Two pairs that start on one line fold as the larger one only (`[{` … `}]`): the same first line twice would be two arrows in one gutter cell.
    static IReadOnlyList<FoldRegion> Distinct(List<FoldRegion> sorted)
    {
        var kept = new List<FoldRegion>(); foreach (var r in sorted) if (kept.Count == 0 || kept[^1].StartLine != r.StartLine) kept.Add(r); return kept;
    }
}

/// The folds the person has closed, and the view of the buffer without the hidden lines. Pure: the control only asks which buffer line sits on which row and draws the arrows.
public sealed class FoldState
{
    readonly HashSet<int> _closed = new(); IReadOnlyList<FoldRegion> _regions = Array.Empty<FoldRegion>(); Dictionary<int, FoldRegion> _by = new(); int[] _rows = Array.Empty<int>();
    public IReadOnlyList<FoldRegion> Regions => _regions;
    public int RowCount => _rows.Length;

    /// Called with the regions of the current text (after every edit, or when a language is set): closed folds whose first line still starts a region stay closed, the others open.
    public void Update(IReadOnlyList<FoldRegion> regions, int lineCount)
    {
        _regions = regions; _by = regions.GroupBy(r => r.StartLine).ToDictionary(g => g.Key, g => g.First()); _closed.RemoveWhere(s => !_by.ContainsKey(s)); Rebuild(lineCount);
    }

    /// The region that starts on `line`, or null.
    public FoldRegion? At(int line) => _by.TryGetValue(line, out var r) ? r : null;
    public bool IsClosed(int line) => _closed.Contains(line);
    public bool Toggle(int line, int lineCount) { if (At(line) is null) return false; if (!_closed.Remove(line)) _closed.Add(line); Rebuild(lineCount); return true; }
    public void Open(int line, int lineCount) { if (_closed.Remove(line)) Rebuild(lineCount); }
    public void CloseAll(int lineCount) { foreach (var r in _regions) _closed.Add(r.StartLine); Rebuild(lineCount); }
    public void OpenAll(int lineCount) { _closed.Clear(); Rebuild(lineCount); }

    /// The buffer line shown on `row` (rows count only the visible lines).
    public int LineOf(int row) => _rows.Length == 0 ? row : _rows[Math.Clamp(row, 0, _rows.Length - 1)];
    /// The row of `line`, or of the closed fold that hides it.
    public int RowOf(int line)
    {
        int lo = 0, hi = _rows.Length - 1, best = 0; while (lo <= hi) { int mid = (lo + hi) / 2; if (_rows[mid] <= line) { best = mid; lo = mid + 1; } else hi = mid - 1; } return best;
    }
    /// The line that is visible in place of `line` (itself, or the first line of the closed fold that hides it): the caret must never sit in a hidden line.
    public int VisibleLine(int line) => LineOf(RowOf(line));
    /// Opens every closed fold that hides `line` (a search hit, an error, Ctrl+G inside a fold).
    public void Reveal(int line, int lineCount) { bool any = false; foreach (var r in _regions) if (_closed.Contains(r.StartLine) && line > r.StartLine && line <= r.EndLine) { _closed.Remove(r.StartLine); any = true; } if (any) Rebuild(lineCount); }

    void Rebuild(int lineCount)
    {
        var rows = new List<int>(lineCount); int line = 0;
        while (line < lineCount)
        {
            rows.Add(line);
            if (_closed.Contains(line) && At(line) is { } r) line = Math.Max(line + 1, r.EndLine + 1); else line++;
        }
        _rows = rows.ToArray();
    }
}
