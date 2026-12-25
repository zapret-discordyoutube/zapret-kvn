using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Diagnostics;

/// What the support archive keeps (port of `diagnostics/export.py`). Values under secret-looking keys become "***", every string passes the log redaction,
/// every address of a known server becomes `<сервер node_ref>`: the archive can be sent to a person and read in public.
public sealed class DiagnosticsExport(LogRedactor redactor)
{
    public static readonly IReadOnlySet<string> RedactKeys = new HashSet<string>
    {
        "id", "password", "pass", "token", "publickey", "privatekey", "private_key", "secretkey", "secret_key", "pre_shared_key", "presharedkey", "shortid", "sid", "uuid", "url", "pending_url", "web_page_url",
        "support_url", "link", "auth", "auth_str", "username", "hwid", "subscription_device_id", "uri", "raw_uri", "public_key", "header_protection_key", "client_key", "key", "encryption", "pin_sha256",
        "certificate_sha256", "certificate_public_key_sha256", "password_hash", "salt", "authorization", "proxy_authorization", "cookie", "set_cookie", "obfs_password",
    };
    static readonly HashSet<string> Normalized = RedactKeys.Select(k => k.Replace("_", "").Replace("-", "")).ToHashSet();
    public const int LogLines = 5000;

    static string KeyForm(string key) => key.ToLowerInvariant().Replace("_", "").Replace("-", "");

    /// `_redact`: a copy of the document with the secrets removed; the original is never changed.
    public JsonNode? Redact(JsonNode? value) => value switch
    {
        JsonObject o => new JsonObject(o.Select(kv => KeyValuePair.Create(kv.Key, Normalized.Contains(KeyForm(kv.Key)) ? JsonValue.Create("***") : Redact(kv.Value)))),
        JsonArray a => new JsonArray(a.Select(Redact).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var s) => JsonValue.Create(redactor.RedactLine(s)),
        null => null,
        _ => value.DeepClone(),
    };

    /// The text of a log line the way the archive keeps it.
    public string RedactLine(string line) => redactor.RedactLine(line);

    static readonly JsonSerializerOptions Ascii = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Default };
    static readonly JsonSerializerOptions Utf8Text = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// Writes the archive: `state_redacted.json`, `meta.json`, `recent_logs.txt` (the last 5000 lines), `runtime_errors.json`, `runtime_redacted.json`.
    /// `servers` are registered first, so their addresses are masked in the logs and the errors as well.
    public string Write(string zipPath, JsonNode state, IEnumerable<(string Id, string Server)> servers, IReadOnlyList<string> logs, JsonNode? runtimeErrors, JsonNode? runtime, string appVersion, DateTimeOffset? now = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        redactor.Registry.RegisterServers(servers);
        var meta = new JsonObject { ["app_version"] = appVersion, ["timestamp"] = (now ?? DateTimeOffset.UtcNow).ToString("o"), ["platform"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription, ["runtime"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription };
        var tail = logs.Skip(Math.Max(0, logs.Count - LogLines)).Select(redactor.RedactLine);
        var tmp = zipPath + ".tmp"; File.Delete(tmp);
        using (var file = File.Create(tmp))
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
        {
            Add(archive, "state_redacted.json", Redact(state)!.ToJsonString(Ascii));
            Add(archive, "meta.json", meta.ToJsonString(Ascii));
            Add(archive, "recent_logs.txt", string.Join("\n", tail));
            Add(archive, "runtime_errors.json", (Redact(runtimeErrors) ?? new JsonArray()).ToJsonString(Utf8Text));
            Add(archive, "runtime_redacted.json", (runtime is null ? new JsonObject { ["schema"] = 1, ["components"] = new JsonObject(), ["available"] = false } : Redact(runtime))!.ToJsonString(Utf8Text));
        }
        File.Move(tmp, zipPath, overwrite: true);
        return zipPath;
    }

    static void Add(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open(); stream.Write(new UTF8Encoding(false).GetBytes(text));
    }

    // ---- the support bundle: logs of install/start appended to the archive (port of support/bundle.py) ----

    /// Only these files of the log folder go into the archive: anything else may hold other people's data and is not taken without a decision.
    public static readonly string[] SupportLogFiles = { "app.log", "errors.log", "problems.json", "update.log", "update_error.log", "update_stall.log", "startup.log" };
    public const int MaxTailBytes = 256 * 1024, SupportFormat = 1;
    static readonly System.Text.RegularExpressions.Regex UserProfile = new(@"([A-Za-z]:[\\/]+Users[\\/]+)[^\\/\s""']+", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex HomeProfile = new(@"(/(?:home|Users)/)[^/\s""']+", System.Text.RegularExpressions.RegexOptions.Compiled);
    static readonly System.Text.RegularExpressions.Regex LongSecret = new(@"\b(token|password|passwd|secret|key|uuid)\b(\s*[=:]\s*)[^\s""',;]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// A log without links, secrets and the name of the Windows account.
    public string RedactSupportText(string text)
    {
        var cleaned = redactor.RedactLine(text);
        cleaned = UserProfile.Replace(cleaned, "$1<user>");
        cleaned = HomeProfile.Replace(cleaned, "$1<user>");
        return LongSecret.Replace(cleaned, "$1$2***");
    }

    /// Python `str.splitlines()`: a line ends at \n, \r, \r\n and at the separators \v \f \x1c-\x1e \x85 \u2028 \u2029.
    public static IEnumerable<string> SplitLines(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\n' or '\r' or '\v' or '\f' or '\x1c' or '\x1d' or '\x1e' or '\x85' or '\u2028' or '\u2029')
            {
                yield return text[start..i];
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                start = i + 1;
            }
        }
        if (start < text.Length) yield return text[start..];
    }

    static string? TailText(string path, int maxBytes)
    {
        byte[] data; long size;
        try
        {
            using var stream = File.OpenRead(path); size = stream.Length; stream.Seek(Math.Max(0, size - maxBytes), SeekOrigin.Begin);
            using var buffer = new MemoryStream(); stream.CopyTo(buffer); data = buffer.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        var text = Encoding.UTF8.GetString(data);
        // The first line of a tail is cut in the middle: it must not pass for a whole one.
        if (size > maxBytes) { int nl = text.IndexOf('\n'); if (nl >= 0) text = text[(nl + 1)..]; }
        return text;
    }

    public sealed record SupportBundleResult(string Path, IReadOnlyList<string> Included, IReadOnlyList<string> Missing);

    /// Appends ready-made files (the last path-test log) to an archive written by `Write`. The text goes through the support redaction again: a log is handed on, so a name that slipped in must not survive.
    public void AppendFiles(string zipPath, IEnumerable<(string Name, byte[] Bytes)> files)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update); var existing = archive.Entries.Select(e => e.FullName).ToHashSet();
        foreach (var (name, bytes) in files) if (!existing.Contains(name)) Add(archive, name, string.Join("\n", SplitLines(new UTF8Encoding(false).GetString(bytes)).Select(redactor.RedactLine)));
    }

    /// Appends the install/start logs and `support.json` to an archive written by `Write`.
    public SupportBundleResult AppendSupportFiles(string zipPath, string logDirectory, string appVersion, string mirrorTag = "", DateTimeOffset? now = null, int maxTailBytes = MaxTailBytes)
    {
        var included = new List<string>(); var missing = new List<string>();
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update);
        var existing = archive.Entries.Select(e => e.FullName).ToHashSet();
        foreach (var name in SupportLogFiles)
        {
            var text = TailText(Path.Combine(logDirectory, name), maxTailBytes); var arc = "logs/" + name;
            if (text is null || existing.Contains(arc)) { missing.Add(name); continue; }
            Add(archive, arc, string.Join("\n", SplitLines(text).Select(RedactSupportText)));
            included.Add(name);
        }
        var info = new JsonObject
        {
            ["support_format"] = SupportFormat, ["app_version"] = appVersion, ["created"] = (now ?? DateTimeOffset.UtcNow).ToString("o"), ["platform"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            ["runtime"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, ["mirror"] = mirrorTag, ["log_files"] = new JsonArray(included.Select(i => (JsonNode?)i).ToArray()), ["log_files_missing"] = new JsonArray(missing.Select(i => (JsonNode?)i).ToArray()),
        };
        Add(archive, "support.json", info.ToJsonString(Utf8Text));
        return new SupportBundleResult(zipPath, included, missing);
    }
}
