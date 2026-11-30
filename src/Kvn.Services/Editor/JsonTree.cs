using System.Globalization;
using System.Text;
namespace Kvn.Services.Editor;

public enum JKind { Object, Array, String, Number, Bool, Null }

/// One value of a JSON text with its place in it (`Start`..`End`, End exclusive, offsets into the whole text). Objects keep their members, arrays their items.
public sealed class JNode
{
    public JKind Kind; public int Start, End; public bool Closed = true;   // a container or a string that was not closed before the text (or the line) ended is not Closed
    public string Text = "";                                              // String: the decoded value; Number/Bool/Null: the literal
    public List<JMember> Members = new(); public List<JNode> Items = new();
    public JNode? Parent;
    public bool IsInteger => Kind == JKind.Number && Text.IndexOfAny(new[] { '.', 'e', 'E' }) < 0;
}

/// `"key": value`; `Value` is null while the value has not been typed yet, `Colon` is -1 without a colon.
public sealed class JMember { public JNode Key = null!; public JNode? Value; public int Colon = -1; public int End; }

/// A tolerant JSON reader: it never throws, it keeps going over mistakes, so the editor can complete and check a text that is half typed. The strict check of the syntax stays with `System.Text.Json`; this tree only has to be right for text that is valid, and good enough while it is not.
public static class JsonTree
{
    public static JNode? Parse(string text)
    {
        int i = 0; Skip(text, ref i); if (i >= text.Length) return null;
        return Value(text, ref i, null, 0);
    }

    const int MaxDepth = 200;

    static void Skip(string s, ref int i) { while (i < s.Length && (s[i] is ' ' or '\t' or '\n' or '\r' or '﻿')) i++; }

    static JNode Value(string s, ref int i, JNode? parent, int depth)
    {
        char c = s[i];
        if (depth > MaxDepth) { var deep = new JNode { Kind = JKind.Null, Start = i, End = s.Length, Parent = parent, Closed = false }; i = s.Length; return deep; }
        if (c == '{') return Obj(s, ref i, parent, depth);
        if (c == '[') return Arr(s, ref i, parent, depth);
        if (c == '"') return Str(s, ref i, parent);
        int start = i;
        if (c == '-' || char.IsDigit(c)) { while (i < s.Length && (char.IsDigit(s[i]) || s[i] is '.' or 'e' or 'E' or '+' or '-')) i++; return new JNode { Kind = JKind.Number, Start = start, End = i, Text = s[start..i], Parent = parent }; }
        while (i < s.Length && char.IsLetter(s[i])) i++;
        if (i == start) i++;   // a stray character: step over it
        var word = s[start..i];
        return new JNode { Kind = word is "true" or "false" ? JKind.Bool : JKind.Null, Start = start, End = i, Text = word, Parent = parent, Closed = word is "true" or "false" or "null" };
    }

    /// A string ends at its closing quote, or at the end of the line when there is none (JSON has no multi-line strings).
    static JNode Str(string s, ref int i, JNode? parent)
    {
        int start = i++; var sb = new StringBuilder(); bool closed = false;
        while (i < s.Length && s[i] != '\n')
        {
            char c = s[i];
            if (c == '"') { closed = true; i++; break; }
            if (c == '\\' && i + 1 < s.Length && s[i + 1] != '\n')
            {
                char n = s[i + 1]; i += 2;
                switch (n)
                {
                    case 'n': sb.Append('\n'); break; case 't': sb.Append('\t'); break; case 'r': sb.Append('\r'); break; case 'b': sb.Append('\b'); break; case 'f': sb.Append('\f'); break;
                    case 'u' when i + 4 <= s.Length && int.TryParse(s.AsSpan(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code): sb.Append((char)code); i += 4; break;
                    default: sb.Append(n); break;
                }
                continue;
            }
            sb.Append(c); i++;
        }
        return new JNode { Kind = JKind.String, Start = start, End = i, Text = sb.ToString(), Closed = closed, Parent = parent };
    }

    static JNode Obj(string s, ref int i, JNode? parent, int depth)
    {
        var node = new JNode { Kind = JKind.Object, Start = i, Parent = parent }; i++;
        while (true)
        {
            Skip(s, ref i);
            if (i >= s.Length) { node.Closed = false; break; }
            char c = s[i];
            if (c == '}') { i++; break; }
            if (c == ',') { i++; continue; }
            if (c == ']') { node.Closed = false; break; }   // the parent array closes here: this object was left open
            if (c != '"') { i++; continue; }                  // junk where a key should be
            var member = new JMember { Key = Str(s, ref i, node) }; member.End = i; node.Members.Add(member);
            Skip(s, ref i);
            if (i < s.Length && s[i] == ':') { member.Colon = i; i++; Skip(s, ref i); if (i < s.Length && s[i] is not (',' or '}' or ']')) { member.Value = Value(s, ref i, node, depth + 1); member.End = member.Value.End; } else member.End = member.Colon + 1; }
        }
        node.End = i; return node;
    }

    static JNode Arr(string s, ref int i, JNode? parent, int depth)
    {
        var node = new JNode { Kind = JKind.Array, Start = i, Parent = parent }; i++;
        while (true)
        {
            Skip(s, ref i);
            if (i >= s.Length) { node.Closed = false; break; }
            char c = s[i];
            if (c == ']') { i++; break; }
            if (c == ',') { i++; continue; }
            if (c == '}') { node.Closed = false; break; }
            node.Items.Add(Value(s, ref i, node, depth + 1));
        }
        node.End = i; return node;
    }
}
