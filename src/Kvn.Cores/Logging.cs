namespace Kvn.Cores;

/// Exact-string secret redaction: the session knows every secret it generated or loaded (relay and protect passwords, user ids, keys), so captured
/// core output has precisely those strings replaced, instead of guessing with patterns.
public sealed class SecretRedactor
{
    readonly object _lock = new(); readonly List<string> _secrets = new();
    public void Add(string? secret) { if (string.IsNullOrEmpty(secret) || secret.Length < 4) return; lock (_lock) if (!_secrets.Contains(secret)) _secrets.Add(secret); }
    public string Redact(string line) { string[] s; lock (_lock) s = _secrets.ToArray(); foreach (var x in s) line = line.Replace(x, "***", StringComparison.Ordinal); return line; }
}

/// Bounded, thread-safe tail of a core's output (already redacted); kept for error reports.
public sealed class LogRing(int capacity = 400)
{
    readonly Queue<string> _lines = new(); readonly object _lock = new();
    public void Append(string line) { lock (_lock) { _lines.Enqueue(line); while (_lines.Count > capacity) _lines.Dequeue(); } }
    public IReadOnlyList<string> Tail(int n = 20) { lock (_lock) return _lines.Skip(Math.Max(0, _lines.Count - n)).ToList(); }
}
