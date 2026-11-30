using Kvn.Services.Editor;
using Xunit;
namespace Kvn.Tests;

/// Several carets, on real text: the 20 real winws2 presets and the real sing-box template. The reference is plain string arithmetic (edits applied from the end of the text), which shares no code with the editor.
public class MultiCaretTests
{
    static string Corpus(string name) => Path.Combine(AppContext.BaseDirectory, "corpus", name);
    static List<string> Texts() { var t = Directory.GetFiles(Corpus("winws2"), "*.txt").OrderBy(f => f).Select(File.ReadAllText).ToList(); t.Add(File.ReadAllText(Corpus("singbox-default.json"))); return t; }
    static TextPos PosOf(string text, int offset) { int line = 0, last = 0; for (int i = 0; i < offset; i++) if (text[i] == '\n') { line++; last = i + 1; } return new TextPos(line, offset - last); }
    static int OffsetOf(string text, TextPos p) { int o = 0; for (int i = 0; i < p.Line; i++) o = text.IndexOf('\n', o) + 1; return o + p.Col; }

    /// Edits (from, to, text) on a string, last first, the way a person would do it by hand; returns the text and the carets' new offsets.
    static (string Text, List<int> Carets) Reference(string text, List<(int From, int To, string Ins)> edits)
    {
        var s = text; for (int i = edits.Count - 1; i >= 0; i--) s = s[..edits[i].From] + edits[i].Ins + s[edits[i].To..];
        var carets = new List<int>(); int shift = 0; foreach (var e in edits) { carets.Add(e.From + shift + e.Ins.Length); shift += e.Ins.Length - (e.To - e.From); } return (s, carets);
    }

    [Fact]
    public void Typing_deleting_and_pasting_at_several_carets_equals_plain_string_arithmetic_and_undoes_in_one_step()
    {
        var rnd = new Random(20261130); int trials = 0;
        foreach (var text in Texts())
            for (int t = 0; t < 120; t++)
            {
                // k carets (some with a selection) at distinct places, at least 3 characters apart
                int k = rnd.Next(2, 7); var offs = new SortedSet<int>(); while (offs.Count < k) { int o = rnd.Next(2, text.Length - 2); if (offs.All(x => Math.Abs(x - o) > 6)) offs.Add(o); }
                var ranges = offs.Select(o => (From: o, To: rnd.Next(3) == 0 ? Math.Min(text.Length, o + rnd.Next(1, 4)) : o)).ToList();
                var model = new EditorModel(text.Replace("\r\n", "\n")); var norm = model.Buffer.Text;
                var normRanges = ranges.Select(r => (r.From, r.To)).ToList(); bool first = true;
                foreach (var (from, to) in normRanges) { var a = PosOf(norm, from); var b = PosOf(norm, to); if (first) { model.MoveTo(a, false); if (to != from) model.MoveTo(b, true); first = false; } else { model.AddCaret(a); if (to != from) model.MoveTo(b, true); } }
                int op = rnd.Next(5); string typed = op switch { 0 => "ab", 1 => "\n", 2 => "x", _ => "" };
                var edits = normRanges.Select(r => op switch
                {
                    3 => r.From != r.To ? (r.From, r.To, "") : (r.From - 1, r.From, ""),     // backspace
                    4 => r.From != r.To ? (r.From, r.To, "") : (r.From, r.From + 1, ""),     // delete
                    _ => (r.From, r.To, typed),
                }).ToList();
                var (expected, carets) = Reference(norm, edits);
                if (op <= 2) { if (op == 1) model.EnterAll(); else model.TypeAll(typed); if (op == 1) { /* Enter keeps the indent: the reference below adds it */ expected = null!; } } else if (op == 3) model.BackspaceAll(); else model.DeleteForwardAll();
                if (op == 1)
                {
                    // the line break carries the indent of its own line (and one level after an opening bracket): the same arithmetic by hand
                    var hand = normRanges.Select(r => { var line = norm[..r.From].Split('\n')[^1]; var indent = new string(line.TakeWhile(c => c is ' ' or '\t').ToArray()); if (line.TrimEnd().EndsWith('{') || line.TrimEnd().EndsWith('[')) indent += "  "; return (r.From, r.To, "\n" + indent); }).ToList();
                    (expected, carets) = Reference(norm, hand);
                }
                Assert.Equal(expected, model.Buffer.Text); trials++;
                var got = model.Selections.Select(s => OffsetOf(model.Buffer.Text, s.Caret)).OrderBy(x => x).ToList(); Assert.Equal(carets.OrderBy(x => x).ToList(), got);
                Assert.All(model.Selections, s => Assert.Equal(s.Anchor, s.Caret));   // after an edit every selection is a bare caret
                model.Undo(); Assert.Equal(norm, model.Buffer.Text);     // ONE undo step for all the carets
                model.Redo(); Assert.Equal(expected, model.Buffer.Text);
            }
        Assert.True(trials >= 2000, $"{trials} trials");
    }

    [Fact]
    public void Ctrl_D_adds_every_occurrence_one_by_one_and_typing_replaces_them_all_like_a_string_replace_on_every_real_preset()
    {
        int checkedPresets = 0;
        foreach (var file in Directory.GetFiles(Corpus("winws2"), "*.txt").OrderBy(f => f))
        {
            var text = File.ReadAllText(file).Replace("\r\n", "\n"); var model = new EditorModel(text);
            int at = text.IndexOf("--wf-tcp", StringComparison.Ordinal); if (at < 0) at = text.IndexOf("--", StringComparison.Ordinal); if (at < 0) continue;
            model.MoveTo(PosOf(text, at + 3), false); Assert.True(model.AddNextOccurrence());   // no selection yet: selects the word
            var word = model.SelectedText; Assert.NotEqual("", word); int count = model.FindAll(word, matchCase: true).Count; int presses = 0;
            while (model.AddNextOccurrence()) { presses++; Assert.True(presses < 1000); }
            Assert.Equal(count, model.Selections.Count); Assert.Equal(count - 1, model.Extras.Count);
            Assert.False(model.AddNextOccurrence());   // all taken: nothing more to add
            model.TypeAll("zz"); Assert.Equal(text.Replace(word, "zz"), model.Buffer.Text); checkedPresets++;
        }
        Assert.True(checkedPresets >= 15, $"{checkedPresets} presets");
    }

    [Fact]
    public void Carets_added_above_and_below_type_in_the_same_column_on_the_real_template_and_Escape_takes_them_away()
    {
        var model = new EditorModel(File.ReadAllText(Corpus("singbox-default.json")).Replace("\r\n", "\n")); var before = model.Buffer.Text;
        model.MoveTo(new TextPos(10, 2), false); model.AddCaretVertical(+1); model.AddCaretVertical(+1); model.AddCaretVertical(-1);   // below, below, and then above the topmost
        Assert.Equal(4, model.Selections.Count);
        var lines = model.Selections.Select(s => s.Caret.Line).ToList(); Assert.Equal(lines.Distinct().Count(), lines.Count);
        var cols = model.Selections.ToDictionary(x => x.Caret.Line, x => x.Caret.Col); var beforeLines = lines.ToDictionary(l => l, l => model.Buffer.Line(l));
        model.TypeAll("//");
        foreach (var l in lines) Assert.Equal(beforeLines[l][..cols[l]] + "//" + beforeLines[l][cols[l]..], model.Buffer.Line(l));   // each line got the text at its own caret
        model.Undo(); Assert.Equal(before, model.Buffer.Text);
        model.ClearExtras(); Assert.False(model.HasExtras);
    }

    [Fact]
    public void Moving_all_carets_keeps_their_order_and_carets_that_meet_become_one()
    {
        var model = new EditorModel("alpha\nbeta\ngamma\n"); model.MoveTo(new TextPos(0, 0), false); model.AddCaret(new TextPos(1, 0)); model.AddCaret(new TextPos(2, 0));
        model.RightAll(false); model.RightAll(false); Assert.All(model.Selections, s => Assert.Equal(2, s.Caret.Col));
        model.EndAll(false); Assert.Equal(new[] { 5, 4, 5 }, model.Selections.Select(s => s.Caret.Col).ToArray());
        model.UpAll(false); Assert.Equal(new[] { 0, 4, 4 }, model.Selections.Select(x => x.Caret.Col).ToArray());   // the one on the first line goes to its start, the others keep their column as far as the line above goes
        model.UpAll(false); Assert.Equal(2, model.Selections.Count);   // the two on the first line met at its start: one caret
    }
}
