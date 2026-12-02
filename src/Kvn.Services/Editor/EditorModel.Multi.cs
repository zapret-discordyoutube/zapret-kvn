namespace Kvn.Services.Editor;

/// More than one caret (Ctrl+D, Ctrl+Alt+Up/Down, Alt+click). The main selection stays `Caret`/`Anchor` as everywhere else; the others are `Extras`. A command that does not know about extras (find, comment, indent, undo…) is preceded by `ClearExtras()` by the view;
/// typing, deleting, pasting and moving have an `All` form here. All the edits of one keystroke are made bottom-up and form ONE undo step, so the places above them do not shift while they are made.
public sealed partial class EditorModel
{
    readonly List<(TextPos Anchor, TextPos Caret)> _extras = new();
    public IReadOnlyList<(TextPos Anchor, TextPos Caret)> Extras => _extras;
    public bool HasExtras => _extras.Count > 0;
    /// Every selection, the main one included, in document order.
    public IReadOnlyList<(TextPos Anchor, TextPos Caret)> Selections => Sorted();

    List<(TextPos Anchor, TextPos Caret)> Sorted()
    {
        var all = new List<(TextPos Anchor, TextPos Caret)> { (Anchor, Caret) }; all.AddRange(_extras); all.Sort((x, y) => TextPos.Min(x.Anchor, x.Caret).CompareTo(TextPos.Min(y.Anchor, y.Caret)));
        // selections that overlap are one; two bare carets in one place are one
        var merged = new List<(TextPos Anchor, TextPos Caret)>();
        foreach (var s in all)
        {
            if (merged.Count > 0)
            {
                var last = merged[^1]; var lastStart = TextPos.Min(last.Anchor, last.Caret); var lastEnd = TextPos.Max(last.Anchor, last.Caret); var start = TextPos.Min(s.Anchor, s.Caret); var end = TextPos.Max(s.Anchor, s.Caret);
                if (start < lastEnd || start == lastEnd && lastStart == lastEnd && start == end) { var e = TextPos.Max(lastEnd, end); merged[^1] = last.Caret >= last.Anchor ? (lastStart, e) : (e, lastStart); continue; }
            }
            merged.Add(s);
        }
        return merged;
    }
    /// The index in `Selections` of the one that holds the main caret.
    int MainIndex(List<(TextPos Anchor, TextPos Caret)> sel) { for (int i = 0; i < sel.Count; i++) if (TextPos.Min(sel[i].Anchor, sel[i].Caret) <= Caret && Caret <= TextPos.Max(sel[i].Anchor, sel[i].Caret)) return i; return 0; }

    public void ClearExtras() { if (_extras.Count == 0) return; _extras.Clear(); Changed?.Invoke(); }

    /// Alt+click: another caret where the pointer is (clicking on an existing one takes it away).
    public void AddCaret(TextPos at)
    {
        at = Buffer.Clamp(at); var i = _extras.FindIndex(e => e.Caret == at && e.Anchor == at); if (i >= 0) { _extras.RemoveAt(i); Changed?.Invoke(); return; }
        if (Caret == at && Anchor == at) return; _extras.Add((Anchor, Caret)); Anchor = Caret = at; WantedColumn = at.Col; Changed?.Invoke();
    }

    /// Ctrl+D: with nothing selected the word under the caret is selected; then every press adds the next occurrence of the selected text (after the last selection, round the end of the text). False when there is no further one.
    public bool AddNextOccurrence()
    {
        if (!HasSelection) { SelectWordAt(Caret); return HasSelection; }
        var query = SelectedText; if (query.Length == 0 || query.Contains('\n')) return false;
        var taken = Sorted(); var all = FindAll(query, matchCase: true); if (all.Count == 0) return false; var after = taken.Max(s => TextPos.Max(s.Anchor, s.Caret));
        bool Free((TextPos start, TextPos end) m) => !taken.Any(s => TextPos.Min(s.Anchor, s.Caret) < m.end && m.start < TextPos.Max(s.Anchor, s.Caret));
        var pick = all.Where(m => m.start >= after && Free(m)).Cast<(TextPos start, TextPos end)?>().FirstOrDefault() ?? all.Where(Free).Cast<(TextPos start, TextPos end)?>().FirstOrDefault();
        if (pick is not { } p) return false; _extras.Add((Anchor, Caret)); Anchor = p.start; Caret = p.end; WantedColumn = p.end.Col; Changed?.Invoke(); return true;
    }

    /// Ctrl+Alt+Up / Down: a caret on the line above or below, in the same column (as far as the line goes).
    public void AddCaretVertical(int direction)
    {
        var edge = direction < 0 ? Sorted()[0] : Sorted()[^1]; int line = edge.Caret.Line + direction; if (line < 0 || line >= Buffer.LineCount) return;
        var at = new TextPos(line, Math.Min(WantedColumn, Buffer.Line(line).Length)); if (Sorted().Any(s => s.Caret == at)) return; _extras.Add((Anchor, Caret)); Anchor = Caret = at; Changed?.Invoke();
    }

    /// The selected texts of all carets, one per line (what Ctrl+C takes).
    public string SelectedTextAll() => string.Join("\n", Sorted().Where(s => s.Anchor != s.Caret).Select(s => Buffer.Slice(s.Anchor, s.Caret)));

    // ---------------- editing at every caret
    int[] LineStarts() { var starts = new int[Buffer.LineCount + 1]; for (int i = 0; i < Buffer.LineCount; i++) starts[i + 1] = starts[i] + Buffer.Line(i).Length + 1; return starts; }
    static int Offset(int[] starts, TextPos p) => starts[p.Line] + p.Col;
    TextPos PosOf(int[] starts, int offset) { int lo = 0, hi = Buffer.LineCount - 1; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (starts[mid] <= offset) lo = mid; else hi = mid - 1; } return new TextPos(lo, Math.Min(offset - starts[lo], Buffer.Line(lo).Length)); }

    /// `edit` says for one selection what to replace: the range (document offsets) and the text, or null for «leave this caret alone».
    void EditAll(Func<(TextPos Anchor, TextPos Caret), int[], (int From, int To, string Text)?> edit)
    {
        var starts = LineStarts(); var sel = Sorted(); var plan = new List<(int From, int To, string Text)>(); int mainIndex = MainIndex(sel);
        for (int i = 0; i < sel.Count; i++)
        {
            var e = edit(sel[i], starts) ?? (Offset(starts, sel[i].Caret), Offset(starts, sel[i].Caret), ""); if (plan.Count > 0 && e.From < plan[^1].To) e = (plan[^1].To, Math.Max(plan[^1].To, e.To), e.Text);   // overlapping backspaces: the second takes only what is left
            plan.Add(e);
        }
        if (plan.All(p => p.To == p.From && p.Text.Length == 0)) return;
        var step = new Step { CaretBefore = Caret, AnchorBefore = Anchor, Typing = false, At = Clock() };
        for (int i = plan.Count - 1; i >= 0; i--)
        {
            var (from, to, text) = plan[i]; var a = PosOf(starts, from); var b = PosOf(starts, to); var removed = Buffer.Delete(a, b); if (text.Length > 0) Buffer.Insert(a, text); step.Edits.Add(new Edit(a, removed, text));
        }
        var after = LineStarts(); long shift = 0; var carets = new List<TextPos>();
        foreach (var (from, to, text) in plan) { carets.Add(PosOf(after, (int)(from + shift + text.Length))); shift += text.Length - (to - from); }
        step.End = carets[mainIndex]; step.CaretAfter = step.End; _undo.Add(step); if (_undo.Count > 2000) _undo.RemoveAt(0); _redo.Clear();
        _extras.Clear(); for (int i = 0; i < carets.Count; i++) if (i != mainIndex) _extras.Add((carets[i], carets[i]));
        Caret = Anchor = carets[mainIndex]; WantedColumn = Caret.Col; Changed?.Invoke();
    }

    public void TypeAll(string text) { text = text.Replace("\r\n", "\n").Replace('\r', '\n'); EditAll((s, st) => (Offset(st, TextPos.Min(s.Anchor, s.Caret)), Offset(st, TextPos.Max(s.Anchor, s.Caret)), text)); }
    /// One piece of the clipboard per caret when the text has exactly as many lines as there are carets; otherwise the whole text at each.
    public void PasteAll(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n'); var parts = text.Split('\n'); var sel = Sorted(); int n = 0;
        EditAll((s, st) => (Offset(st, TextPos.Min(s.Anchor, s.Caret)), Offset(st, TextPos.Max(s.Anchor, s.Caret)), parts.Length == sel.Count ? parts[n++] : text));
    }
    public void BackspaceAll() => EditAll((s, st) =>
    {
        int a = Offset(st, TextPos.Min(s.Anchor, s.Caret)), b = Offset(st, TextPos.Max(s.Anchor, s.Caret)); if (a != b) return (a, b, ""); return a == 0 ? null : (a - 1, a, "");
    });
    public void DeleteForwardAll() => EditAll((s, st) =>
    {
        int a = Offset(st, TextPos.Min(s.Anchor, s.Caret)), b = Offset(st, TextPos.Max(s.Anchor, s.Caret)); if (a != b) return (a, b, ""); return a >= st[^1] - 1 ? null : (a, a + 1, "");
    });
    /// A line break at every caret, keeping the indent of its own line.
    public void EnterAll() => EditAll((s, st) =>
    {
        var start = TextPos.Min(s.Anchor, s.Caret); var line = Buffer.Line(start.Line)[..Math.Min(start.Col, Buffer.Line(start.Line).Length)]; var indent = new string(line.TakeWhile(c => c is ' ' or '\t').ToArray());
        if (line.TrimEnd().EndsWith('{') || line.TrimEnd().EndsWith('[')) indent += IndentUnit; return (Offset(st, start), Offset(st, TextPos.Max(s.Anchor, s.Caret)), "\n" + indent);
    });

    // ---------------- moving every caret
    void MoveAll(Func<TextPos, TextPos> move, bool extend)
    {
        var sel = Sorted(); int mainIdx = MainIndex(sel); var moved = sel.Select(x => { var to = Buffer.Clamp(move(x.Caret)); return (Anchor: extend ? x.Anchor : to, Caret: to); }).ToList();
        _extras.Clear(); var seen = new HashSet<TextPos> { moved[mainIdx].Caret };
        for (int i = 0; i < moved.Count; i++) if (i != mainIdx && seen.Add(moved[i].Caret)) _extras.Add(moved[i]);   // carets that met are one
        Anchor = moved[mainIdx].Anchor; Caret = moved[mainIdx].Caret; WantedColumn = Caret.Col; Changed?.Invoke();
    }
    public void LeftAll(bool extend) => MoveAll(p => p.Col > 0 ? new TextPos(p.Line, p.Col - 1) : p.Line > 0 ? new TextPos(p.Line - 1, Buffer.Line(p.Line - 1).Length) : p, extend);
    public void RightAll(bool extend) => MoveAll(p => p.Col < Buffer.Line(p.Line).Length ? new TextPos(p.Line, p.Col + 1) : p.Line < Buffer.LineCount - 1 ? new TextPos(p.Line + 1, 0) : p, extend);
    public void UpAll(bool extend) => MoveAll(p => p.Line == 0 ? new TextPos(0, 0) : new TextPos(p.Line - 1, Math.Min(p.Col, Buffer.Line(p.Line - 1).Length)), extend);
    public void DownAll(bool extend) => MoveAll(p => p.Line >= Buffer.LineCount - 1 ? Buffer.End : new TextPos(p.Line + 1, Math.Min(p.Col, Buffer.Line(p.Line + 1).Length)), extend);
    public void HomeAll(bool extend) => MoveAll(p => { var line = Buffer.Line(p.Line); int first = line.Length - line.TrimStart().Length; return new TextPos(p.Line, p.Col == first ? 0 : first); }, extend);
    public void EndAll(bool extend) => MoveAll(p => new TextPos(p.Line, Buffer.Line(p.Line).Length), extend);
}
