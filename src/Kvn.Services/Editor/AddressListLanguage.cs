using System.Text.RegularExpressions;
using Kvn.Routing;
namespace Kvn.Services.Editor;

/// The «Мимо TUN» list: IP addresses and subnets separated by lines, commas, spaces or semicolons, `#` starts a comment. Each entry is checked by the very reader that applies the list (`TunBypass.ParseAddresses`), so the editor and the tunnel never disagree about what is valid.
public sealed class AddressListLanguage : IEditorLanguage
{
    public static readonly AddressListLanguage Instance = new();
    static readonly Regex Entry = new(@"[^\s,;]+", RegexOptions.Compiled);
    public string Name => "addresses"; public string? CommentPrefix => "#";
    public IReadOnlyList<FoldRegion> Folds(TextBuffer buffer) => FoldRegions.Paragraphs(buffer);

    static (string Code, int CommentAt) Split(string line) { int hash = line.IndexOf('#'); return hash < 0 ? (line, line.Length) : (line[..hash], hash); }

    public IReadOnlyList<Token> Tokenize(string line)
    {
        var tokens = new List<Token>(); var (code, hash) = Split(line);
        foreach (Match m in Entry.Matches(code)) tokens.Add(new Token(m.Index, m.Length, TokenKind.Value));
        if (hash < line.Length) tokens.Add(new Token(hash, line.Length - hash, TokenKind.Comment));
        return tokens;
    }

    public IReadOnlyList<Diagnostic> Diagnose(TextBuffer buffer)
    {
        var found = new List<Diagnostic>();
        for (int i = 0; i < buffer.LineCount; i++)
            foreach (Match m in Entry.Matches(Split(buffer.Line(i)).Code))
            {
                var parsed = TunBypass.ParseAddresses(m.Value); if (parsed.Errors.Count == 0) continue;
                var message = parsed.Errors[0]; int colon = message.IndexOf("»: ", StringComparison.Ordinal); if (colon >= 0) message = message[(colon + 3)..];   // the entry is underlined: the message gives the reason
                found.Add(new Diagnostic(i, m.Index, m.Index + m.Length, Severity.Error, char.ToUpper(message[0]) + message[1..]));
            }
        return found;
    }

    public Completion? Complete(TextBuffer buffer, TextPos caret, bool explicitRequest) => null;
    public string? Describe(TextBuffer buffer, TextPos pos) => null;
}
