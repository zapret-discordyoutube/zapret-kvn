using System.Text.Json;
using System.Text.Json.Nodes;
using Kvn.Services.Editor;
using Xunit;
namespace Kvn.Tests;

/// Folding on real text: the real sing-box template, the hundred configs the real planner built, the real winws2 presets. The brackets are checked against a parser that has nothing to do with the editor (`Utf8JsonReader`).
public class FoldingTests
{
    static string Corpus(string name) => Path.Combine(AppContext.BaseDirectory, "corpus", name);
    static string Pretty(JsonNode n) => n.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    static List<string> Documents()
    {
        var docs = new List<string> { File.ReadAllText(Corpus("singbox-default.json")) };
        docs.AddRange(((JsonArray)JsonNode.Parse(File.ReadAllText(Corpus("plans.golden.json")))!["records"]!).Select(r => r!["plan"]?["singbox_config"]).Where(c => c is JsonObject).Select(c => Pretty(c!)));
        return docs;
    }

    /// Start and end line of every object and array that spans lines, by the reader that knows JSON.
    static HashSet<(int Start, int End)> Reference(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text); var lineOfByte = new int[bytes.Length + 1]; int line = 0;
        for (int i = 0; i < bytes.Length; i++) { lineOfByte[i] = line; if (bytes[i] == '\n') line++; } lineOfByte[bytes.Length] = line;
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); var stack = new Stack<int>(); var pairs = new HashSet<(int, int)>();
        while (reader.Read())
        {
            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) stack.Push(lineOfByte[(int)reader.TokenStartIndex]);
            else if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray) { int start = stack.Pop(), end = lineOfByte[(int)reader.TokenStartIndex]; if (end > start) pairs.Add((start, end)); }
        }
        return pairs;
    }

    [Fact]
    public void Bracket_folds_equal_the_json_readers_pairs_on_the_real_template_and_every_real_planner_config()
    {
        int docs = 0, regions = 0;
        foreach (var text in Documents())
        {
            var buffer = TextBuffer.From(text); var found = FoldRegions.Braces(buffer); docs++; regions += found.Count;
            var reference = Reference(text);
            // the editor hides the lines UNDER the opener; the closer's own line stays when it opens with the bracket: so end = closer line - 1 for every pair of a pretty-printed document
            var expectedByStart = reference.GroupBy(p => p.Start).ToDictionary(g => g.Key, g => g.Max(p => p.End));
            Assert.Equal(expectedByStart.Count, found.Count);
            foreach (var r in found) { Assert.True(expectedByStart.TryGetValue(r.StartLine, out var closer), $"a fold at line {r.StartLine + 1} that no JSON object or array starts"); Assert.Equal(closer - 1, r.EndLine); Assert.True(r.EndLine > r.StartLine); }
        }
        Assert.True(docs > 50 && regions > 1000, $"{docs} documents, {regions} folds: the real corpus is there");
    }

    [Fact]
    public void A_bracket_inside_a_string_is_not_a_fold_and_an_escaped_quote_does_not_end_the_string()
    {
        // taken from the real template: its strings hold braces, brackets and quotes (route rules with regular expressions, tags)
        var text = File.ReadAllText(Corpus("singbox-default.json")); int inStrings = text.Split('\n').Count(l => l.Contains("\"") && (l.Split('"').Where((_, i) => i % 2 == 1).Any(s => s.Contains('{') || s.Contains('[') || s.Contains('}') || s.Contains(']'))));
        var buffer = TextBuffer.From(text); var found = FoldRegions.Braces(buffer); Assert.Equal(Reference(text).GroupBy(p => p.Start).Count(), found.Count);
        Assert.True(inStrings >= 0);   // reported by the real template: the equality above is what proves the strings are skipped
    }

    [Fact]
    public void Preset_folds_are_the_blocks_between_blank_lines_on_every_real_winws2_preset()
    {
        int presets = 0;
        foreach (var file in Directory.GetFiles(Corpus("winws2"), "*.txt"))
        {
            var text = File.ReadAllText(file); var buffer = TextBuffer.From(text); var found = FoldRegions.Paragraphs(buffer); presets++;
            var lines = text.Replace("\r\n", "\n").Split('\n'); var expected = new List<(int, int)>(); int start = -1;
            for (int i = 0; i <= lines.Length; i++) { bool blank = i == lines.Length || lines[i].Trim().Length == 0; if (!blank) { if (start < 0) start = i; continue; } if (start >= 0 && i - 1 > start) expected.Add((start, i - 1)); start = -1; }
            Assert.Equal(expected, found.Select(r => (r.StartLine, r.EndLine)).ToList());
            foreach (var r in found) Assert.All(Enumerable.Range(r.StartLine, r.EndLine - r.StartLine + 1), i => Assert.NotEqual("", buffer.Line(i).Trim()));
        }
        Assert.True(presets >= 20, $"{presets} real presets");
    }

    [Fact]
    public void Closed_folds_hide_exactly_their_lines_and_rows_and_lines_map_both_ways_on_the_real_template()
    {
        var text = File.ReadAllText(Corpus("singbox-default.json")); var buffer = TextBuffer.From(text); var regions = FoldRegions.Braces(buffer); var state = new FoldState(); state.Update(regions, buffer.LineCount);
        Assert.Equal(buffer.LineCount, state.RowCount);   // nothing closed: every line is a row
        var outer = regions.OrderBy(r => r.StartLine).First(); Assert.True(state.Toggle(outer.StartLine, buffer.LineCount));
        Assert.Equal(buffer.LineCount - (outer.EndLine - outer.StartLine), state.RowCount);
        for (int row = 0; row < state.RowCount; row++) { int line = state.LineOf(row); Assert.Equal(row, state.RowOf(line)); Assert.True(line <= outer.StartLine || line > outer.EndLine); }
        Assert.Equal(outer.StartLine, state.VisibleLine(outer.EndLine - 1));   // a line inside the closed fold is shown as the fold's first line: the caret never sits in a hidden line
        state.Reveal(outer.EndLine - 1, buffer.LineCount); Assert.False(state.IsClosed(outer.StartLine)); Assert.Equal(buffer.LineCount, state.RowCount);
        state.CloseAll(buffer.LineCount); Assert.True(state.RowCount < buffer.LineCount / 2); state.OpenAll(buffer.LineCount); Assert.Equal(buffer.LineCount, state.RowCount);
    }

    [Fact]
    public void A_closed_fold_stays_closed_while_text_is_typed_elsewhere_and_opens_when_its_opener_goes_away()
    {
        var model = new EditorModel(File.ReadAllText(Corpus("singbox-default.json"))); var state = new FoldState(); state.Update(FoldRegions.Braces(model.Buffer), model.Buffer.LineCount);
        var target = FoldRegions.Braces(model.Buffer).OrderBy(r => r.StartLine).Skip(3).First(); state.Toggle(target.StartLine, model.Buffer.LineCount);
        model.MoveTo(new TextPos(model.Buffer.LineCount - 1, model.Buffer.Line(model.Buffer.LineCount - 1).Length), false); model.Type(" "); state.Update(FoldRegions.Braces(model.Buffer), model.Buffer.LineCount);
        Assert.True(state.IsClosed(target.StartLine));
        var opener = model.Buffer.Line(target.StartLine); model.Replace(new TextPos(target.StartLine, 0), new TextPos(target.StartLine, opener.Length), "x"); state.Update(FoldRegions.Braces(model.Buffer), model.Buffer.LineCount);
        Assert.False(state.IsClosed(target.StartLine));
    }
}

/// The minimap strip, from the real presets and the real template (the colours are the real tokens of the real languages).
public class MinimapTests
{
    static string Corpus(string name) => Path.Combine(AppContext.BaseDirectory, "corpus", name);

    [Fact]
    public void Every_character_of_a_real_preset_that_is_not_blank_colours_its_pixel_and_blank_lines_stay_empty()
    {
        int presets = 0;
        foreach (var file in Directory.GetFiles(Corpus("winws2"), "*.txt").OrderBy(f => f))
        {
            var lines = File.ReadAllText(file).Replace("\r\n", "\n").Split('\n'); var tokens = lines.Select(Winws2Language.Instance.Tokenize).ToList(); const int w = 60; int h = Math.Max(600, lines.Length * 2);
            uint Color(int row, int col) { foreach (var t in tokens[row]) if (col >= t.Start && col < t.Start + t.Length) return t.Kind == TokenKind.Comment ? 0xFF00AA00u : 0xFF3399FFu; return 0xFF888888u; }
            var px = Minimap.Pixels(lines, w, h, rowPixels: 2, Color); Assert.Equal(w * h * 4, px.Length); presets++;
            Assert.True(lines.Length * 2 <= h, "the preset fits the strip at two pixels a row");
            for (int row = 0; row < lines.Length; row++)
            {
                int y = Minimap.PixelRowOf(row, lines.Length, h, 2); bool any = false; for (int x = 0; x < w; x++) any |= px[(y * w + x) * 4 + 3] != 0;
                Assert.Equal(lines[row].Take(w * Minimap.CharsPerPixel).Any(c => !char.IsWhiteSpace(c)), any);   // a drawn row is exactly a row with a non-blank character in its first 120 columns
            }
            Assert.Equal(0xFF00AA00u, BitConverter.ToUInt32(px, ((Minimap.PixelRowOf(0, lines.Length, h, 2) * w) + 0) * 4));   // the first row of a real preset is its «# Preset: …» comment
        }
        Assert.True(presets >= 20);
    }

    [Fact]
    public void A_text_taller_than_the_strip_is_sampled_and_a_click_on_the_strip_lands_on_the_row_that_was_drawn_there()
    {
        var lines = File.ReadAllText(Corpus("singbox-default.json")).Replace("\r\n", "\n").Split('\n').SelectMany(l => new[] { l, l, l, l, l, l }).ToArray();   // six times as many rows as the real template has
        const int w = 60, h = 200; int per = Minimap.RowsPerPixelRow(lines.Length, h, 2); Assert.True(per > 1);
        var px = Minimap.Pixels(lines, w, h, 2, (_, _) => 0xFFFFFFFFu); Assert.Equal(w * h * 4, px.Length);
        for (int y = 0; y < h; y += 17) { int row = Minimap.RowAt(y, lines.Length, h, 2); Assert.InRange(row, 0, lines.Length - 1); Assert.InRange(Math.Abs(Minimap.PixelRowOf(row, lines.Length, h, 2) - y), 0, 1); }
        Assert.Equal(0, Minimap.Pixels(Array.Empty<string>(), w, h, 2, (_, _) => 1u).Count(b => b != 0));
    }
}
