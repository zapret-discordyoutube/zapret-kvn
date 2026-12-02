using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Editor;

public enum TokenKind { Plain, Comment, Option, Operator, Value, Number, Path, String, Key, Keyword, Punctuation, Error }
public readonly record struct Token(int Start, int Length, TokenKind Kind);
public enum Severity { Error, Warning, Hint }
public sealed record Diagnostic(int Line, int Start, int End, Severity Severity, string Message);
public sealed record CompletionItem(string Label, string InsertText, string Detail, string Kind);
/// What to offer for the word at the caret: `Start..End` on `Line` is the text that the chosen item replaces.
public sealed record Completion(int Line, int Start, int End, IReadOnlyList<CompletionItem> Items);

/// What the editor needs to know about a language; the editor itself knows only text. The same split as in the editor of ZapretGUI (diagnose, complete, describe).
public interface IEditorLanguage
{
    string Name { get; }
    string? CommentPrefix { get; }
    IReadOnlyList<Token> Tokenize(string line);
    IReadOnlyList<Diagnostic> Diagnose(TextBuffer buffer);
    Completion? Complete(TextBuffer buffer, TextPos caret, bool explicitRequest);
    string? Describe(TextBuffer buffer, TextPos pos);
    /// Where the text can be folded (brackets by default; line-based languages fold paragraphs).
    IReadOnlyList<FoldRegion> Folds(TextBuffer buffer) => FoldRegions.Braces(buffer);
}

/// winws2 arguments, one per line (`#` starts a comment). The catalog of options with their summaries is the one of the ZapretGUI project (`tools/gen_winws_options.py` exports it): the hints are the same in both apps.
public sealed class Winws2Language : IEditorLanguage
{
    public sealed record Option(string Name, string Arg, string Scope, string Value, string Summary, string Repeat, string[] Values, string Placeholder, long? IntMin, long? IntMax);
    public static readonly Winws2Language Instance = new();
    readonly Dictionary<string, Option> _by = new(StringComparer.Ordinal); readonly List<Option> _all = new();
    public IReadOnlyList<Option> Options => _all;
    public string Name => "winws2"; public string? CommentPrefix => "#";
    public IReadOnlyList<FoldRegion> Folds(TextBuffer buffer) => FoldRegions.Paragraphs(buffer);

    Winws2Language()
    {
        using var s = typeof(Winws2Language).Assembly.GetManifestResourceStream("winws2-options.json") ?? throw new InvalidOperationException("the winws2 option catalog is not embedded");
        foreach (var o in JsonNode.Parse(s)!["options"]!.AsArray())
        {
            var opt = new Option(o!["name"]!.GetValue<string>(), o["arg"]!.GetValue<string>(), o["scope"]!.GetValue<string>(), o["value"]!.GetValue<string>(), o["summary"]!.GetValue<string>(), o["repeat"]!.GetValue<string>(),
                o["values"]?.AsArray().Select(v => v!.GetValue<string>()).ToArray() ?? Array.Empty<string>(), o["placeholder"]?.GetValue<string>() ?? "", o["int_min"]?.GetValue<long>(), o["int_max"]?.GetValue<long>());
            _all.Add(opt); _by[opt.Name] = opt;
        }
    }
    public Option? Find(string name) => _by.TryGetValue(name, out var o) ? o : null;

    public IReadOnlyList<Token> Tokenize(string line)
    {
        var tokens = new List<Token>(); int i = 0; while (i < line.Length && char.IsWhiteSpace(line[i])) i++; if (i >= line.Length) return tokens;
        if (line[i] == '#') { tokens.Add(new Token(i, line.Length - i, TokenKind.Comment)); return tokens; }
        if (!(line[i] == '-' && i + 1 < line.Length && line[i + 1] == '-')) { tokens.Add(new Token(i, line.Length - i, TokenKind.Error)); return tokens; }
        int nameEnd = i + 2; while (nameEnd < line.Length && line[nameEnd] != '=' && !char.IsWhiteSpace(line[nameEnd])) nameEnd++;
        tokens.Add(new Token(i, nameEnd - i, Find(line[(i + 2)..nameEnd]) is null ? TokenKind.Error : TokenKind.Option));
        if (nameEnd < line.Length && line[nameEnd] == '=')
        {
            tokens.Add(new Token(nameEnd, 1, TokenKind.Operator)); int v = nameEnd + 1;
            // the value is cut at ':' (parameters of a Lua function) and ',' so that numbers, files and words get their own colours
            while (v < line.Length)
            {
                int e = v; while (e < line.Length && line[e] != ':' && line[e] != ',') e++; var piece = line[v..e];
                if (piece.Length > 0) tokens.Add(new Token(v, piece.Length, piece.StartsWith('@') || piece.Contains("@") && piece.Contains('/') ? TokenKind.Path : long.TryParse(piece, out _) || piece.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? TokenKind.Number : TokenKind.Value));
                if (e < line.Length) tokens.Add(new Token(e, 1, TokenKind.Punctuation)); v = e + 1;
            }
        }
        return tokens;
    }

    public IReadOnlyList<Diagnostic> Diagnose(TextBuffer buffer)
    {
        var result = new List<Diagnostic>(); var seen = new Dictionary<string, int>();
        for (int n = 0; n < buffer.LineCount; n++)
        {
            var line = buffer.Line(n); var t = line.Trim(); if (t.Length == 0 || t.StartsWith('#')) continue; int at = line.Length - line.TrimStart().Length;
            if (!t.StartsWith("--")) { result.Add(new Diagnostic(n, at, line.Length, Severity.Error, "Строка должна начинаться с «--» (опция) или «#» (комментарий)")); continue; }
            int eq = t.IndexOf('='); var name = (eq < 0 ? t[2..] : t[2..eq]).Trim(); var value = eq < 0 ? null : t[(eq + 1)..];
            if (Find(name) is not { } opt) { result.Add(new Diagnostic(n, at, at + 2 + name.Length, Severity.Warning, $"Неизвестная опция --{name}")); continue; }
            if (opt.Arg == "none" && value is { Length: > 0 }) result.Add(new Diagnostic(n, at, line.Length, Severity.Warning, $"--{name} не принимает значения"));
            if (opt.Arg == "required" && (value is null || value.Length == 0)) result.Add(new Diagnostic(n, at, line.Length, Severity.Error, $"--{name} требует значения: --{name}=…"));
            if (value is { Length: > 0 } && opt.Value == "int" && long.TryParse(value, out var num) && (opt.IntMin is { } lo && num < lo || opt.IntMax is { } hi && num > hi)) result.Add(new Diagnostic(n, at + 2 + name.Length + 1, line.Length, Severity.Warning, $"Значение вне допустимых пределов ({opt.IntMin}…{opt.IntMax})"));
            if (opt.Repeat == "once" && seen.TryGetValue(name, out var first)) result.Add(new Diagnostic(n, at, at + 2 + name.Length, Severity.Warning, $"--{name} уже указана в строке {first + 1}")); else seen[name] = n;
        }
        return result;
    }

    public Completion? Complete(TextBuffer buffer, TextPos caret, bool explicitRequest)
    {
        var line = buffer.Line(caret.Line); var head = line[..Math.Min(caret.Col, line.Length)]; var trimmed = head.TrimStart();
        if (trimmed.StartsWith("--") && trimmed.IndexOf('=') is var eq && eq >= 0)
        {
            var name = trimmed[2..eq]; if (Find(name) is not { Values.Length: > 0 } opt) return null; int valueStart = head.Length - trimmed.Length + eq + 1; var typed = head[valueStart..];
            var items = opt.Values.Where(v => v.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Select(v => new CompletionItem(v, v, opt.Placeholder == v ? "пример" : "", "value")).ToList();
            return items.Count == 0 ? null : new Completion(caret.Line, valueStart, caret.Col, items);
        }
        if (trimmed.Length > 0 && !trimmed.StartsWith('-')) return null; if (trimmed.StartsWith('#')) return null;
        var word = trimmed.TrimStart('-'); if (!explicitRequest && trimmed.Length == 0) return null; int start = head.Length - trimmed.Length;
        var found = _all.Where(o => o.Name.StartsWith(word, StringComparison.OrdinalIgnoreCase)).Concat(_all.Where(o => !o.Name.StartsWith(word, StringComparison.OrdinalIgnoreCase) && word.Length >= 2 && o.Name.Contains(word, StringComparison.OrdinalIgnoreCase))).Take(60)
            .Select(o => new CompletionItem("--" + o.Name, "--" + o.Name + (o.Arg == "required" ? "=" : ""), o.Summary, "option")).ToList();
        return found.Count == 0 ? null : new Completion(caret.Line, start, caret.Col, found);
    }

    public string? Describe(TextBuffer buffer, TextPos pos)
    {
        var line = buffer.Line(pos.Line); foreach (var t in Tokenize(line)) if (t.Kind is TokenKind.Option or TokenKind.Error && pos.Col >= t.Start && pos.Col <= t.Start + t.Length && Find(line.Substring(t.Start + 2, t.Length - 2)) is { } o)
            return $"--{o.Name}\n{o.Summary}" + (o.Arg switch { "required" => "\nЗначение: обязательно", "optional" => "\nЗначение: по желанию (через =)", _ => "\nБез значения" }) + (o.Values.Length > 0 ? "\nВарианты: " + string.Join(", ", o.Values) : "");
        return null;
    }
}

/// JSON of the sing-box config: colours for keys, strings, numbers and literals, and the position of a syntax error. (Completion and error marks from the schema come on top of this.)
public sealed class JsonLanguage : IEditorLanguage
{
    public static readonly JsonLanguage Instance = new();
    public string Name => "json"; public string? CommentPrefix => null;

    public IReadOnlyList<Token> Tokenize(string line)
    {
        var tokens = new List<Token>(); int i = 0;
        while (i < line.Length)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '"') { int e = i + 1; while (e < line.Length && line[e] != '"') e += line[e] == '\\' ? 2 : 1; e = Math.Min(e + 1, line.Length); int k = e; while (k < line.Length && line[k] == ' ') k++; tokens.Add(new Token(i, e - i, k < line.Length && line[k] == ':' ? TokenKind.Key : TokenKind.String)); i = e; }
            else if (c is '{' or '}' or '[' or ']' or ',' or ':') { tokens.Add(new Token(i, 1, TokenKind.Punctuation)); i++; }
            else if (char.IsDigit(c) || c == '-') { int e = i + 1; while (e < line.Length && (char.IsDigit(line[e]) || line[e] is '.' or 'e' or 'E' or '+' or '-')) e++; tokens.Add(new Token(i, e - i, TokenKind.Number)); i = e; }
            else { int e = i; while (e < line.Length && char.IsLetter(line[e])) e++; if (e == i) e = i + 1; tokens.Add(new Token(i, e - i, line[i..e] is "true" or "false" or "null" ? TokenKind.Keyword : TokenKind.Error)); i = e; }
        }
        return tokens;
    }

    public IReadOnlyList<Diagnostic> Diagnose(TextBuffer buffer)
    {
        var text = buffer.Text; if (text.Trim().Length == 0) return Array.Empty<Diagnostic>();
        try { using var _ = JsonDocument.Parse(text); return Array.Empty<Diagnostic>(); }
        catch (JsonException e)
        {
            int line = (int)Math.Clamp(e.LineNumber ?? 0, 0, buffer.LineCount - 1); int col = (int)Math.Clamp(e.BytePositionInLine ?? 0, 0, buffer.Line(line).Length);
            return new[] { new Diagnostic(line, col, Math.Min(buffer.Line(line).Length, col + 1), Severity.Error, "Ошибка JSON: " + Russian(e.Message.Split(" Path:")[0])) };
        }
    }
    /// The reader's English sentence in a person's words (the position is shown by the underline).
    static string Russian(string message)
    {
        if (message.Contains("invalid within a JSON string") || message.Contains("unterminated", StringComparison.OrdinalIgnoreCase)) return "строка не закрыта: нет закрывающей кавычки";
        if (message.Contains("trailing comma")) return "лишняя запятая перед закрывающей скобкой";
        if (message.Contains("after a property name")) return "после имени поля нужно двоеточие";
        if (message.Contains("invalid start of a property name")) return "здесь ожидалось имя поля в кавычках";
        if (message.Contains("invalid start of a value") || message.Contains("expected a value", StringComparison.OrdinalIgnoreCase)) return "здесь ожидалось значение";
        if (message.Contains("is invalid after a value")) return "после значения нужна запятая или закрывающая скобка";
        if (message.Contains("end of data") || message.Contains("Expected depth") || message.Contains("end of the JSON")) return "не хватает закрывающей скобки или кавычки";
        if (message.Contains("is invalid within a JSON string") ) return "в строке недопустимый символ";
        return message;
    }
    public Completion? Complete(TextBuffer buffer, TextPos caret, bool explicitRequest) => null;
    public string? Describe(TextBuffer buffer, TextPos pos) => null;
}
