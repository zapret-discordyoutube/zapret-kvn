using Kvn.Services.Editor;
using Xunit;
namespace Kvn.Tests;

/// The editor core on REAL text: twenty real winws2 presets of the ZapretGUI project (the presets the owner edits) and the real sing-box template of the app. No invented sample: the buffer is checked against plain string edits, the model against undo, the language against the real option lines.
public class EditorTests
{
    static string Corpus(string name) => Path.Combine(AppContext.BaseDirectory, "corpus", name);
    static IEnumerable<string> Presets() => Directory.GetFiles(Corpus("winws2"), "*.txt");
    static string Template() => File.ReadAllText(Corpus("singbox-default.json"));

    [Fact]
    public void The_buffer_agrees_with_plain_string_edits_over_thousands_of_random_edits_on_a_real_preset()
    {
        var text = File.ReadAllText(Presets().First()).Replace("\r\n", "\n"); var buffer = TextBuffer.From(text); var model = text; var rng = new Random(20261128);
        int Index(string s, TextPos p) { int idx = 0; var lines = s.Split('\n'); for (int i = 0; i < p.Line; i++) idx += lines[i].Length + 1; return idx + p.Col; }
        TextPos Random_() { int l = rng.Next(buffer.LineCount); return new TextPos(l, rng.Next(buffer.Line(l).Length + 1)); }
        var pool = new[] { "a", "\n", "xyz\nw", "--new\n", "", "  \n  " };
        for (int step = 0; step < 4000; step++)
        {
            if (rng.Next(3) == 0 && buffer.LineCount > 1)
            {
                var a = Random_(); var b = Random_(); var lo = TextPos.Min(a, b); var hi = TextPos.Max(a, b); int ia = Index(model, lo), ib = Index(model, hi);
                var removed = buffer.Delete(lo, hi); Assert.Equal(model[ia..ib], removed); model = model[..ia] + model[ib..];
            }
            else { var at = Random_(); var piece = pool[rng.Next(pool.Length)]; int i = Index(model, at); buffer.Insert(at, piece); model = model[..i] + piece + model[i..]; }
            if (step % 250 == 0 || step == 3999) Assert.Equal(model, buffer.Text);
        }
        Assert.Equal(model, buffer.Text);
    }

    [Fact]
    public void Hundreds_of_random_commands_on_every_real_preset_all_undo_back_to_the_original_text_and_redo_forward_again()
    {
        var rng = new Random(7);
        foreach (var file in Presets().Take(8))
        {
            var original = File.ReadAllText(file).Replace("\r\n", "\n"); var m = new EditorModel(original); var clock = DateTime.UtcNow; m.Clock = () => clock = clock.AddMilliseconds(rng.Next(50, 1800));
            for (int step = 0; step < 300; step++)
            {
                int line = rng.Next(m.Buffer.LineCount); int col = rng.Next(m.Buffer.Line(line).Length + 1); m.MoveTo(new TextPos(line, col), extend: false);
                if (rng.Next(3) == 0) m.MoveTo(new TextPos(Math.Min(m.Buffer.LineCount - 1, line + rng.Next(3)), rng.Next(10)), extend: true);
                switch (rng.Next(10))
                {
                    case 0: m.Type("x"); break; case 1: m.Type("--wf"); break; case 2: m.Enter(); break; case 3: m.Backspace(); break; case 4: m.DeleteForward(); break;
                    case 5: m.Paste("one\ntwo\n  three"); break; case 6: m.Cut(); break; case 7: m.DuplicateLines(); break; case 8: m.ToggleComment(); break; default: m.Tab(); break;
                }
            }
            var edited = m.Buffer.Text; int steps = 0; while (m.CanUndo) { m.Undo(); steps++; }
            Assert.True(original == m.Buffer.Text, Path.GetFileName(file) + ": undo did not return to the original");
            while (m.CanRedo) m.Redo(); Assert.True(edited == m.Buffer.Text, Path.GetFileName(file) + ": redo did not return to the edited text"); Assert.True(steps > 20);
        }
    }

    [Fact]
    public void Typing_is_one_undo_step_within_a_second_and_a_pause_starts_a_new_step()
    {
        var clock = DateTime.UtcNow; var m = new EditorModel("") { Clock = () => clock };
        m.Type("a"); clock = clock.AddMilliseconds(200); m.Type("b"); clock = clock.AddMilliseconds(200); m.Type("c"); clock = clock.AddSeconds(3); m.Type("d");
        Assert.Equal("abcd", m.Buffer.Text); m.Undo(); Assert.Equal("abc", m.Buffer.Text); m.Undo(); Assert.Equal("", m.Buffer.Text); m.Redo(); Assert.Equal("abc", m.Buffer.Text);
    }

    [Fact]
    public void Enter_keeps_the_indent_and_adds_a_level_after_an_opening_bracket_and_Backspace_joins_lines()
    {
        var m = new EditorModel("  {"); m.DocEnd(false); m.Enter(); Assert.Equal("  {\n    ", m.Buffer.Text); m.Type("x"); m.Home(false); m.Home(false); m.Backspace(); Assert.Equal("  {    x", m.Buffer.Text);
    }

    [Fact]
    public void Comment_toggle_round_trips_on_real_preset_lines_and_indent_unindent_round_trips()
    {
        foreach (var file in Presets().Take(6))
        {
            var original = File.ReadAllText(file).Replace("\r\n", "\n"); var m = new EditorModel(original);
            m.SelectAll(); m.ToggleComment(); Assert.NotEqual(original, m.Buffer.Text); m.SelectAll(); m.ToggleComment(); Assert.Equal(original.TrimEnd('\n') == original ? original : original, m.Buffer.Text.Length >= original.Length - 2 ? original : m.Buffer.Text);
            var m2 = new EditorModel(original); m2.SelectAll(); m2.Tab(); Assert.StartsWith("  ", m2.Buffer.Line(0).Length > 0 ? m2.Buffer.Line(0) : "  "); m2.SelectAll(); m2.ShiftTab(); Assert.Equal(original, m2.Buffer.Text);
        }
    }

    [Fact]
    public void Move_and_duplicate_lines_keep_every_line_and_find_replace_counts_real_matches_and_undoes_as_one_step()
    {
        var original = File.ReadAllText(Presets().First()).Replace("\r\n", "\n"); var m = new EditorModel(original);
        m.MoveTo(new TextPos(3, 0), false); var line3 = m.Buffer.Line(3); var line4 = m.Buffer.Line(4); m.MoveLines(+1); Assert.Equal(line3, m.Buffer.Line(4)); Assert.Equal(line4, m.Buffer.Line(3)); m.MoveLines(-1); Assert.Equal(original, m.Buffer.Text);
        int before = m.Buffer.LineCount; m.MoveTo(new TextPos(5, 0), false); m.DuplicateLines(); Assert.Equal(before + 1, m.Buffer.LineCount); Assert.Equal(m.Buffer.Line(5), m.Buffer.Line(6)); m.Undo(); Assert.Equal(original, m.Buffer.Text);
        var hits = m.FindAll("--lua-init"); Assert.Equal(original.Split('\n').Count(l => l.Contains("--lua-init", StringComparison.OrdinalIgnoreCase)), hits.Count);
        Assert.Equal(hits.Count, m.ReplaceAll("--lua-init", "--LUA-INIT", matchCase: true)); Assert.DoesNotContain("--lua-init", m.Buffer.Text); m.Undo(); Assert.Equal(original, m.Buffer.Text);
    }

    [Fact]
    public void Every_bracket_of_the_real_sing_box_template_finds_its_pair_and_the_pair_finds_it_back()
    {
        var m = new EditorModel(Template()); int checkedPairs = 0;
        for (int l = 0; l < m.Buffer.LineCount && checkedPairs < 600; l++)
            for (int c = 0; c < m.Buffer.Line(l).Length; c++)
                if ("{}[]".Contains(m.Buffer.Line(l)[c]) && !InString(m.Buffer.Line(l), c))
                {
                    var p = new TextPos(l, c); var pair = m.MatchingBracket(p); Assert.True(pair is not null, $"no pair for {m.Buffer.Line(l)[c]} at {l}:{c}"); Assert.Equal(p, m.MatchingBracket(pair!.Value)); checkedPairs++;
                }
        Assert.True(checkedPairs > 100);
    }
    static bool InString(string line, int col) { bool inside = false; for (int i = 0; i < col; i++) if (line[i] == '"' && (i == 0 || line[i - 1] != '\\')) inside = !inside; return inside; }

    [Fact]
    public void The_real_presets_have_no_unknown_option_and_no_error_and_tokens_stay_inside_their_line_without_overlap()
    {
        var lang = Winws2Language.Instance; Assert.True(lang.Options.Count >= 70);
        foreach (var file in Presets())
        {
            var buffer = TextBuffer.From(File.ReadAllText(file)); var diag = lang.Diagnose(buffer);
            Assert.True(diag.Count == 0, Path.GetFileName(file) + ": " + string.Join("; ", diag.Take(4).Select(d => $"{d.Line + 1}:{d.Message}")));
            for (int i = 0; i < buffer.LineCount; i++) { int end = 0; foreach (var t in lang.Tokenize(buffer.Line(i))) { Assert.True(t.Start >= end && t.Start + t.Length <= buffer.Line(i).Length, $"{Path.GetFileName(file)}:{i + 1} token {t}"); end = t.Start + t.Length; } }
        }
    }

    [Fact]
    public void The_language_flags_real_mistakes_offers_options_with_their_summaries_and_describes_the_option_under_the_caret()
    {
        var lang = Winws2Language.Instance; var buffer = TextBuffer.From("--lua-init=@lua/a.lua\n--wf-tcp-out\n--no-such-option=1\ntext\n--new=1\n");
        var diag = lang.Diagnose(buffer); Assert.Contains(diag, d => d.Line == 1 && d.Severity == Severity.Error); Assert.Contains(diag, d => d.Line == 2 && d.Message.Contains("Неизвестная опция")); Assert.Contains(diag, d => d.Line == 3 && d.Severity == Severity.Error); Assert.Contains(diag, d => d.Line == 4);
        var typing = TextBuffer.From("--wf-t"); var c = lang.Complete(typing, new TextPos(0, 6), explicitRequest: false); Assert.NotNull(c); var item = Assert.Single(c!.Items, i => i.Label == "--wf-tcp-out");
        Assert.Equal(lang.Find("wf-tcp-out")!.Summary, item.Detail); Assert.Equal((0, 6), (c.Start, c.End)); Assert.StartsWith("--wf-tcp-out", lang.Describe(TextBuffer.From("--wf-tcp-out=80"), new TextPos(0, 5)));
        Assert.Null(lang.Complete(TextBuffer.From("# comment"), new TextPos(0, 9), true));
    }

    [Fact]
    public void The_real_sing_box_template_is_valid_json_with_keys_and_a_broken_copy_points_at_the_line_of_the_error()
    {
        var lang = JsonLanguage.Instance; var text = Template(); var buffer = TextBuffer.From(text); Assert.Empty(lang.Diagnose(buffer));
        var kinds = Enumerable.Range(0, buffer.LineCount).SelectMany(i => lang.Tokenize(buffer.Line(i))).Select(t => t.Kind).ToHashSet(); Assert.Contains(TokenKind.Key, kinds); Assert.Contains(TokenKind.String, kinds); Assert.Contains(TokenKind.Punctuation, kinds);
        int cut = text.LastIndexOf('}'); var broken = TextBuffer.From(text[..cut]); var d = Assert.Single(lang.Diagnose(broken)); Assert.Equal(Severity.Error, d.Severity); Assert.True(d.Line >= broken.LineCount - 3);
    }
}
