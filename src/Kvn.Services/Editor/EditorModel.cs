namespace Kvn.Services.Editor;

/// The behaviour of a code editor without any screen: the caret and the selection, typing, deleting, line breaks with the indent kept, indent and unindent, word and page moves, undo and redo with typing grouped, line operations, comments, find and replace,
/// matching brackets. The view only draws it and forwards keys and the mouse; every rule is here and is tested on real text.
public sealed partial class EditorModel
{
    public TextBuffer Buffer { get; }
    public TextPos Caret { get; private set; }
    public TextPos Anchor { get; private set; }
    public string IndentUnit { get; set; } = "  ";
    public string? CommentPrefix { get; set; } = "#";
    /// Replaceable clock: typing within a second of the previous key goes into the same undo step.
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
    public event Action? Changed;   // text, caret or selection changed

    public EditorModel(string text = "") { Buffer = TextBuffer.From(text); }

    public bool HasSelection => Anchor != Caret;
    public TextPos SelStart => TextPos.Min(Anchor, Caret); public TextPos SelEnd => TextPos.Max(Anchor, Caret);
    public string SelectedText => HasSelection ? Buffer.Slice(SelStart, SelEnd) : "";
    public int WantedColumn { get; private set; }

    // ---------------- undo
    sealed record Edit(TextPos At, string Removed, string Inserted);
    sealed class Step { public List<Edit> Edits = new(); public TextPos CaretBefore, AnchorBefore, CaretAfter; public bool Typing; public DateTime At; public TextPos End; }
    readonly List<Step> _undo = new(), _redo = new();
    public bool CanUndo => _undo.Count > 0; public bool CanRedo => _redo.Count > 0;

    void Apply(TextPos a, TextPos b, string text, bool typing)
    {
        a = Buffer.Clamp(a); b = Buffer.Clamp(b); if (a > b) (a, b) = (b, a);
        var removed = Buffer.Delete(a, b); var end = text.Length > 0 ? Buffer.Insert(a, text) : a; var now = Clock();
        var last = _undo.Count > 0 ? _undo[^1] : null;
        if (typing && last is { Typing: true } && last.End == a && (now - last.At).TotalSeconds < 1 && removed.Length == 0 && !text.Contains('\n')) { last.Edits.Add(new Edit(a, removed, text)); last.End = end; last.At = now; last.CaretAfter = end; }
        else
        {
            var step = new Step { CaretBefore = Caret, AnchorBefore = Anchor, Typing = typing, At = now, End = end, CaretAfter = end }; step.Edits.Add(new Edit(a, removed, text)); _undo.Add(step); if (_undo.Count > 2000) _undo.RemoveAt(0);
        }
        _redo.Clear(); Caret = Anchor = end; WantedColumn = end.Col; Changed?.Invoke();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return; var step = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        for (int i = step.Edits.Count - 1; i >= 0; i--) { var e = step.Edits[i]; var end = EndOf(e.At, e.Inserted); Buffer.Delete(e.At, end); if (e.Removed.Length > 0) Buffer.Insert(e.At, e.Removed); }
        _redo.Add(step); Caret = Buffer.Clamp(step.CaretBefore); Anchor = Buffer.Clamp(step.AnchorBefore); WantedColumn = Caret.Col; Changed?.Invoke();
    }

    public void Redo()
    {
        if (_redo.Count == 0) return; var step = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        foreach (var e in step.Edits) { Buffer.Delete(e.At, EndOf(e.At, e.Removed)); if (e.Inserted.Length > 0) Buffer.Insert(e.At, e.Inserted); }
        _undo.Add(step); Caret = Anchor = Buffer.Clamp(step.CaretAfter); WantedColumn = Caret.Col; Changed?.Invoke();
    }

    /// The place at which `text` put at `start` ends.
    static TextPos EndOf(TextPos start, string text) { if (text.Length == 0) return start; var parts = text.Split('\n'); return parts.Length == 1 ? new TextPos(start.Line, start.Col + text.Length) : new TextPos(start.Line + parts.Length - 1, parts[^1].Length); }

    // ---------------- typing and deleting
    public void Type(string text) { Apply(HasSelection ? SelStart : Caret, HasSelection ? SelEnd : Caret, text.Replace("\r\n", "\n").Replace('\r', '\n'), typing: text.Length == 1 && !HasSelection); }
    public void Paste(string text) => Apply(HasSelection ? SelStart : Caret, HasSelection ? SelEnd : Caret, text.Replace("\r\n", "\n").Replace('\r', '\n'), typing: false);
    /// Replaces a range (a chosen completion, a quick fix) as its own undo step and puts the caret after the new text.
    public void Replace(TextPos from, TextPos to, string text) => Apply(from, to, text.Replace("\r\n", "\n").Replace('\r', '\n'), typing: false);
    public string Cut() { var text = SelectedText; if (HasSelection) Apply(SelStart, SelEnd, "", false); return text; }

    public void Backspace()
    {
        if (HasSelection) { Apply(SelStart, SelEnd, "", false); return; }
        if (Caret.Col > 0) Apply(new TextPos(Caret.Line, Caret.Col - 1), Caret, "", false); else if (Caret.Line > 0) Apply(new TextPos(Caret.Line - 1, Buffer.Line(Caret.Line - 1).Length), Caret, "", false);
    }
    public void DeleteForward()
    {
        if (HasSelection) { Apply(SelStart, SelEnd, "", false); return; }
        if (Caret.Col < Buffer.Line(Caret.Line).Length) Apply(Caret, new TextPos(Caret.Line, Caret.Col + 1), "", false); else if (Caret.Line < Buffer.LineCount - 1) Apply(Caret, new TextPos(Caret.Line + 1, 0), "", false);
    }
    public void DeleteWordBack() { if (HasSelection) { Apply(SelStart, SelEnd, "", false); return; } var to = WordLeftOf(Caret); if (to != Caret) Apply(to, Caret, "", false); }

    /// A line break that keeps the indent of the line (and adds one level after an opening bracket).
    public void Enter()
    {
        var line = Buffer.Line(Caret.Line)[..Math.Min(Caret.Col, Buffer.Line(Caret.Line).Length)]; var indent = new string(line.TakeWhile(c => c is ' ' or '\t').ToArray());
        if (line.TrimEnd().EndsWith('{') || line.TrimEnd().EndsWith('[')) indent += IndentUnit;
        Apply(HasSelection ? SelStart : Caret, HasSelection ? SelEnd : Caret, "\n" + indent, false);
    }

    // ---------------- indent
    public void Tab()
    {
        if (!HasSelection || SelStart.Line == SelEnd.Line && !SelectionCoversLines()) { Type(IndentUnit); return; }
        ChangeLines(SelStart.Line, EndLine(), l => IndentUnit + l);
    }
    public void ShiftTab() => ChangeLines(SelStart.Line, EndLine(), l => l.StartsWith(IndentUnit) ? l[IndentUnit.Length..] : l.StartsWith('\t') ? l[1..] : l.TrimStart(' ').Length == l.Length ? l : l[Math.Min(IndentUnit.Length, l.Length - l.TrimStart(' ').Length)..]);
    bool SelectionCoversLines() => SelStart.Col == 0 && SelEnd.Col == Buffer.Line(SelEnd.Line).Length;
    int EndLine() => HasSelection && SelEnd.Col == 0 && SelEnd.Line > SelStart.Line ? SelEnd.Line - 1 : SelEnd.Line;

    /// Rewrites whole lines `first..last` through `change` as one undo step, keeping the selection on the same lines.
    void ChangeLines(int first, int last, Func<string, string> change)
    {
        var a = new TextPos(first, 0); var b = new TextPos(last, Buffer.Line(last).Length); var old = Buffer.Slice(a, b); var text = string.Join("\n", old.Split('\n').Select(change));
        if (text == old) return; var before = (Caret, Anchor); Apply(a, b, text, false); Anchor = new TextPos(first, 0); Caret = new TextPos(last, Buffer.Line(last).Length); _ = before; Changed?.Invoke();
    }

    public void ToggleComment()
    {
        if (CommentPrefix is not { Length: > 0 } c) return; int first = SelStart.Line, last = EndLine();
        bool all = Enumerable.Range(first, last - first + 1).Where(i => Buffer.Line(i).Trim().Length > 0).All(i => Buffer.Line(i).TrimStart().StartsWith(c));
        ChangeLines(first, last, l => { if (l.Trim().Length == 0) return l; int at = l.Length - l.TrimStart().Length; return all ? l[..at] + (l[(at + c.Length)..].StartsWith(' ') ? l[(at + c.Length + 1)..] : l[(at + c.Length)..]) : l[..at] + c + " " + l[at..]; });
    }

    public void DuplicateLines()
    {
        int first = SelStart.Line, last = EndLine(); var block = Buffer.Slice(new TextPos(first, 0), new TextPos(last, Buffer.Line(last).Length));
        var at = new TextPos(last, Buffer.Line(last).Length); Apply(at, at, "\n" + block, false); int n = last - first + 1; Anchor = new TextPos(first + n, 0); Caret = new TextPos(last + n, Buffer.Line(last + n).Length); Changed?.Invoke();
    }
    public void DeleteLines()
    {
        int first = SelStart.Line, last = EndLine();
        if (last < Buffer.LineCount - 1) Apply(new TextPos(first, 0), new TextPos(last + 1, 0), "", false); else if (first > 0) Apply(new TextPos(first - 1, Buffer.Line(first - 1).Length), new TextPos(last, Buffer.Line(last).Length), "", false); else Apply(new TextPos(0, 0), Buffer.End, "", false);
    }
    public void MoveLines(int direction)
    {
        int first = SelStart.Line, last = EndLine(); if (direction < 0 && first == 0 || direction > 0 && last >= Buffer.LineCount - 1) return;
        var block = Buffer.Slice(new TextPos(first, 0), new TextPos(last, Buffer.Line(last).Length)); var other = direction < 0 ? Buffer.Line(first - 1) : Buffer.Line(last + 1);
        int start = direction < 0 ? first - 1 : first, end = direction < 0 ? last : last + 1; Apply(new TextPos(start, 0), new TextPos(end, Buffer.Line(end).Length), direction < 0 ? block + "\n" + other : other + "\n" + block, false);
        int shift = direction; Anchor = new TextPos(first + shift, 0); Caret = new TextPos(last + shift, Buffer.Line(last + shift).Length); Changed?.Invoke();
    }

    // ---------------- caret
    public void MoveTo(TextPos p, bool extend, bool keepWanted = false) { p = Buffer.Clamp(p); Caret = p; if (!extend) Anchor = p; if (!keepWanted) WantedColumn = p.Col; Changed?.Invoke(); }
    public void Left(bool extend) { if (!extend && HasSelection) { MoveTo(SelStart, false); return; } MoveTo(Caret.Col > 0 ? new TextPos(Caret.Line, Caret.Col - 1) : Caret.Line > 0 ? new TextPos(Caret.Line - 1, Buffer.Line(Caret.Line - 1).Length) : Caret, extend); }
    public void Right(bool extend) { if (!extend && HasSelection) { MoveTo(SelEnd, false); return; } MoveTo(Caret.Col < Buffer.Line(Caret.Line).Length ? new TextPos(Caret.Line, Caret.Col + 1) : Caret.Line < Buffer.LineCount - 1 ? new TextPos(Caret.Line + 1, 0) : Caret, extend); }
    public void Up(bool extend, int lines = 1) { if (Caret.Line == 0) { MoveTo(new TextPos(0, 0), extend); return; } int l = Math.Max(0, Caret.Line - lines); MoveTo(new TextPos(l, Math.Min(WantedColumn, Buffer.Line(l).Length)), extend, true); }
    public void Down(bool extend, int lines = 1) { if (Caret.Line >= Buffer.LineCount - 1) { MoveTo(Buffer.End, extend); return; } int l = Math.Min(Buffer.LineCount - 1, Caret.Line + lines); MoveTo(new TextPos(l, Math.Min(WantedColumn, Buffer.Line(l).Length)), extend, true); }
    /// Home goes to the first non-blank character of the line, and to the very start when it is already there.
    public void Home(bool extend) { var line = Buffer.Line(Caret.Line); int first = line.Length - line.TrimStart().Length; MoveTo(new TextPos(Caret.Line, Caret.Col == first ? 0 : first), extend); }
    public void End(bool extend) => MoveTo(new TextPos(Caret.Line, Buffer.Line(Caret.Line).Length), extend);
    public void DocStart(bool extend) => MoveTo(new TextPos(0, 0), extend); public void DocEnd(bool extend) => MoveTo(Buffer.End, extend);
    public void WordLeft(bool extend) => MoveTo(WordLeftOf(Caret), extend); public void WordRight(bool extend) => MoveTo(WordRightOf(Caret), extend);
    public void SelectAll() { Anchor = new TextPos(0, 0); Caret = Buffer.End; Changed?.Invoke(); }
    public void SelectLine(int line) { Anchor = new TextPos(line, 0); Caret = line < Buffer.LineCount - 1 ? new TextPos(line + 1, 0) : Buffer.End; Changed?.Invoke(); }
    public void SelectWordAt(TextPos p)
    {
        p = Buffer.Clamp(p); var line = Buffer.Line(p.Line); if (line.Length == 0) return; int i = Math.Min(p.Col, line.Length - 1); if (!IsWord(line[i]) && i > 0 && IsWord(line[i - 1])) i--;
        int a = i, b = i + 1; if (IsWord(line[i])) { while (a > 0 && IsWord(line[a - 1])) a--; while (b < line.Length && IsWord(line[b])) b++; }
        Anchor = new TextPos(p.Line, a); Caret = new TextPos(p.Line, b); Changed?.Invoke();
    }
    static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
    TextPos WordLeftOf(TextPos p)
    {
        if (p.Col == 0) return p.Line > 0 ? new TextPos(p.Line - 1, Buffer.Line(p.Line - 1).Length) : p; var line = Buffer.Line(p.Line); int i = p.Col;
        while (i > 0 && char.IsWhiteSpace(line[i - 1])) i--; if (i > 0) { bool word = IsWord(line[i - 1]); while (i > 0 && !char.IsWhiteSpace(line[i - 1]) && IsWord(line[i - 1]) == word) i--; } return new TextPos(p.Line, i);
    }
    TextPos WordRightOf(TextPos p)
    {
        var line = Buffer.Line(p.Line); if (p.Col >= line.Length) return p.Line < Buffer.LineCount - 1 ? new TextPos(p.Line + 1, 0) : p; int i = p.Col; bool word = IsWord(line[i]);
        while (i < line.Length && !char.IsWhiteSpace(line[i]) && IsWord(line[i]) == word) i++; while (i < line.Length && char.IsWhiteSpace(line[i])) i++; return new TextPos(p.Line, i);
    }

    // ---------------- find and replace
    public IReadOnlyList<(TextPos start, TextPos end)> FindAll(string query, bool matchCase = false, bool wholeWord = false, bool regex = false)
    {
        var found = new List<(TextPos, TextPos)>(); if (query.Length == 0) return found;
        System.Text.RegularExpressions.Regex? rx = null;
        try { rx = new System.Text.RegularExpressions.Regex(regex ? query : System.Text.RegularExpressions.Regex.Escape(query), (matchCase ? 0 : System.Text.RegularExpressions.RegexOptions.IgnoreCase) | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)); } catch (ArgumentException) { return found; }
        for (int i = 0; i < Buffer.LineCount; i++)
            foreach (System.Text.RegularExpressions.Match m in rx.Matches(Buffer.Line(i)))
            {
                if (m.Length == 0) continue; if (wholeWord && (m.Index > 0 && IsWord(Buffer.Line(i)[m.Index - 1]) || m.Index + m.Length < Buffer.Line(i).Length && IsWord(Buffer.Line(i)[m.Index + m.Length]))) continue;
                found.Add((new TextPos(i, m.Index), new TextPos(i, m.Index + m.Length)));
            }
        return found;
    }
    /// The next match after the caret (wrapping round), selected; false when there is none.
    public bool FindNext(string query, bool forward = true, bool matchCase = false, bool wholeWord = false, bool regex = false)
    {
        var all = FindAll(query, matchCase, wholeWord, regex); if (all.Count == 0) return false;
        var pick = forward ? all.FirstOrDefault(m => m.start >= SelEnd) : all.LastOrDefault(m => m.end <= SelStart); if (pick == default) pick = forward ? all[0] : all[^1];
        Anchor = pick.start; Caret = pick.end; Changed?.Invoke(); return true;
    }
    /// Replaces every match as one undo step; returns how many.
    public int ReplaceAll(string query, string with, bool matchCase = false, bool wholeWord = false, bool regex = false)
    {
        var all = FindAll(query, matchCase, wholeWord, regex); if (all.Count == 0) return 0;
        var before = Buffer.Text; var lines = Enumerable.Range(0, Buffer.LineCount).Select(Buffer.Line).ToArray();
        foreach (var (s, e) in all.AsEnumerable().Reverse()) lines[s.Line] = lines[s.Line][..s.Col] + with + lines[s.Line][e.Col..];
        Apply(new TextPos(0, 0), Buffer.End, string.Join("\n", lines), false); return all.Count;
    }

    /// The bracket that pairs with the one at (or just before) `p`, or null.
    public TextPos? MatchingBracket(TextPos p)
    {
        const string open = "([{", close = ")]}"; p = Buffer.Clamp(p);
        foreach (var at in new[] { p, new TextPos(p.Line, p.Col - 1) })
        {
            if (at.Col < 0 || at.Col >= Buffer.Line(at.Line).Length) continue; char c = Buffer.Line(at.Line)[at.Col]; int o = open.IndexOf(c), k = close.IndexOf(c); if (o < 0 && k < 0) continue;
            int depth = 0; int dir = o >= 0 ? 1 : -1; char same = c, other = o >= 0 ? close[o] : open[k]; int line = at.Line, col = at.Col;
            for (int guard = 0; guard < 200000; guard++)
            {
                var text = Buffer.Line(line);
                for (; col >= 0 && col < text.Length; col += dir) { if (text[col] == same) depth++; else if (text[col] == other) { depth--; if (depth == 0) return new TextPos(line, col); } }
                line += dir; if (line < 0 || line >= Buffer.LineCount) return null; col = dir > 0 ? 0 : Buffer.Line(line).Length - 1;
            }
        }
        return null;
    }
}
