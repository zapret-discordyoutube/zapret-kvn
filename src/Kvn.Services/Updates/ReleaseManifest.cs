using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Kvn.Services.Updates;

public sealed class ManifestException(string message, string code) : Exception(message) { public string Code { get; } = code; }
/// `Offset` and `ZSize`: where the Brotli-compressed bytes of this file lie in the release's pack file (`-1`: the release has no pack, only the installer).
public sealed record FileEntry(string Path, long Size, string Sha256, long ZSize = 0, long Offset = -1);
public sealed record PatchEntry(string FromSha256, string ToSha256, long Size, string Kind = "zstd");
public sealed record InstallerEntry(string Name, long Size, string Sha256);
/// The pack file of a release: the compressed bytes of every file, one after another (named in the signed list, so it is believed only by the hashes of its parts).
public sealed record PackEntry(string Name, long Size);
public sealed record Manifest(string Product, string Channel, string Version, long Created, string Key, IReadOnlyList<FileEntry> Files, InstallerEntry? Installer, IReadOnlyList<PatchEntry> Patches, PackEntry? Pack = null);

/// The signed list of a release (port of `zapret_update/manifest.py`, the reading side): it names everything a version is made of, the files with size and SHA-256 and the installer, and next to it lies an Ed25519 signature over the exact bytes of the list.
/// The program believes a downloaded file only if it is in a list with a good signature: a substituted file does not pass even if a hacked mirror serves it with a matching checksum. Order of checks: the signature over the BYTES first, before any JSON is parsed,
/// then product, channel and version; the version must be newer than the installed one, so an old signed release cannot be passed off as an update.
public static class ReleaseManifest
{
    public const int Schema = 1, MaxManifestBytes = 4 * 1024 * 1024;
    public const string ManifestName = "update-manifest.json", SignatureName = ManifestName + ".sig";
    static readonly Regex ShaRe = new(@"\A[0-9a-f]{64}\z", RegexOptions.Compiled), VersionRe = new(@"\A\d{1,6}(?:\.\d{1,6}){1,3}\z", RegexOptions.Compiled), NameRe = new(@"\A[a-z][a-z0-9-]{0,31}\z", RegexOptions.Compiled);
    static readonly string[] PatchKinds = { "zstd", "bsdiff" }; static readonly Dictionary<string, string> PatchFields = new() { ["zstd"] = "patches", ["bsdiff"] = "bsdiff" };

    /// Python's `repr` of a string (the messages of the reader quote values with `!r`): single quotes unless the text has a single and no double quote, backslash and control characters escaped.
    static string Repr(string? text)
    {
        text ??= ""; var quote = text.Contains('\'') && !text.Contains('"') ? '"' : '\''; var sb = new StringBuilder().Append(quote);
        foreach (var c in text) sb.Append(c switch { '\\' => "\\\\", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", _ when c == quote => "\\" + c, _ when c < 32 || c == 127 => $"\\x{(int)c:x2}", _ => c.ToString() });
        return sb.Append(quote).ToString();
    }

    public static long[] VersionKey(string? version)
    {
        var text = (version ?? "").Trim(); if (!VersionRe.IsMatch(text)) throw new ManifestException($"неверный номер версии: {Repr(version)}", "format");
        var parts = text.Split('.').Select(long.Parse).ToList(); while (parts.Count < 4) parts.Add(0); return parts.ToArray();
    }
    public static int CompareVersions(string left, string right) { var a = VersionKey(left); var b = VersionKey(right); for (int i = 0; i < 4; i++) if (a[i] != b[i]) return a[i] > b[i] ? 1 : -1; return 0; }

    public static byte[] DecodeSignature(string signature)
    {
        byte[] raw; var text = signature.Trim();
        try { raw = text.Length % 4 == 0 && Regex.IsMatch(text, "^[A-Za-z0-9+/]*={0,2}$") ? Convert.FromBase64String(text) : Array.Empty<byte>(); } catch (FormatException) { raw = Array.Empty<byte>(); }
        if (raw.Length != 64) throw new ManifestException("подпись списка выпуска повреждена", "sign"); return raw;
    }

    /// Which of the trusted keys signed the list; an error when none did.
    public static string SigningKeyId(byte[] raw, string signature, IReadOnlyDictionary<string, byte[]> trusted)
    {
        if (raw.Length > MaxManifestBytes) throw new ManifestException("список выпуска слишком велик", "format");
        var signed = DecodeSignature(signature);
        foreach (var (id, key) in trusted) if (Ed25519.Verify(key, signed, raw)) return id;
        throw new ManifestException("подпись списка выпуска не сошлась", "sign");
    }

    public static Manifest LoadSigned(byte[] raw, string signature, IReadOnlyDictionary<string, byte[]> trusted, string product, string channel, string newerThan = "", bool allowSame = false)
    {
        var keyId = SigningKeyId(raw, signature, trusted); JsonNode? payload;
        try { payload = JsonNode.Parse(new UTF8Encoding(false, true).GetString(raw)); } catch (Exception e) when (e is System.Text.Json.JsonException or DecoderFallbackException) { throw new ManifestException($"список выпуска не читается: {e.Message}", "format"); }
        var manifest = Parse(payload);
        if (manifest.Key != keyId) throw new ManifestException("список выпуска подписан не тем ключом, что в нём назван", "key");   // a good signature but another key named: not made by our tool
        if (manifest.Product != product || manifest.Channel != channel) throw new ManifestException($"список выпуска для {manifest.Product}/{manifest.Channel}, а нужен {product}/{channel}", "product");
        if (newerThan.Length > 0) { int gap = CompareVersions(manifest.Version, newerThan); if (gap < 0 || (gap == 0 && !allowSame)) throw new ManifestException($"версия {manifest.Version} не новее установленной {newerThan}", "stale"); }
        return manifest;
    }

    static string Text(JsonNode? n) => n is null ? "" : n is JsonValue v && v.TryGetValue<string>(out var s) ? s : (Kvn.Import.LinkParser.Truthy(n) ? n.ToJsonString() : "");
    static long Size(JsonNode? n) { if (n is JsonValue v && !v.TryGetValue<string>(out _) && !v.TryGetValue<bool>(out _) && v.ToJsonString().All(char.IsAsciiDigit) && long.TryParse(v.ToJsonString(), out var l)) return l; throw new ManifestException("в списке выпуска неверный размер файла", "format"); }
    static string Sha(JsonNode? n) { var t = Text(n); if (!ShaRe.IsMatch(t)) throw new ManifestException("в списке выпуска неверная контрольная сумма", "format"); return t; }

    /// Only the fields of the expected shape of a list that is already verified.
    public static Manifest Parse(JsonNode? payload)
    {
        if (payload is not JsonObject o || !(o["schema"] is JsonValue sv && sv.TryGetValue<long>(out var schema) && schema == Schema)) throw new ManifestException("список выпуска неизвестного вида", "format");
        var product = Text(o["product"]); var channel = Text(o["channel"]); var key = Text(o["key"]);
        if (!NameRe.IsMatch(product) || !NameRe.IsMatch(channel) || !NameRe.IsMatch(key)) throw new ManifestException("в списке выпуска неверный продукт, канал или ключ", "format");
        var version = Text(o["version"]); VersionKey(version);
        long created = o["created"] is JsonValue cv && !cv.TryGetValue<string>(out _) && !cv.TryGetValue<bool>(out _) && long.TryParse(cv.ToJsonString(), out var cl) && cl >= 0 ? cl : throw new ManifestException("в списке выпуска нет времени сборки", "format");
        var files = new List<FileEntry>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (o["files"] is JsonArray fa) foreach (var item in fa)
        {
            if (item is not JsonObject f) throw new ManifestException("в списке выпуска неверная запись файла", "format");
            var entry = new FileEntry(SafeRelativePath(Text(f["path"])), Size(f["size"]), Sha(f["sha256"]), f.ContainsKey("zsize") ? Size(f["zsize"]) : 0, f.ContainsKey("offset") ? Size(f["offset"]) : -1);
            if (!seen.Add(entry.Path)) throw new ManifestException($"файл назван в списке дважды: {entry.Path}", "format"); files.Add(entry);
        }
        InstallerEntry? installer = null;
        if (o["installer"] is { } ri)
        {
            if (ri is not JsonObject io) throw new ManifestException("в списке выпуска неверная запись установщика", "format");
            var name = Text(io["name"]); if (name.Length == 0 || name.Contains('/') || name.Contains('\\') || name is "." or "..") throw new ManifestException("в списке выпуска неверное имя установщика", "format");
            installer = new InstallerEntry(name, Size(io["size"]), Sha(io["sha256"]));
        }
        PackEntry? pack = null;
        if (o["pack"] is { } rp)
        {
            if (rp is not JsonObject po) throw new ManifestException("в списке выпуска неверная запись архива файлов", "format");
            var name = Text(po["name"]); if (name.Length == 0 || name.Contains('/') || name.Contains('\\') || name is "." or "..") throw new ManifestException("в списке выпуска неверное имя архива файлов", "format");
            pack = new PackEntry(name, Size(po["size"]));
            foreach (var f in files) if (f.Offset < 0 || f.ZSize <= 0 && f.Size > 0 || f.Offset + f.ZSize > pack.Size) throw new ManifestException($"файл вне архива файлов: {f.Path}", "format");
        }
        var targets = files.Select(f => f.Sha256).ToHashSet(); var patches = new List<PatchEntry>();
        foreach (var kind in PatchKinds)
            if (o[PatchFields[kind]] is JsonArray pa) foreach (var item in pa)
            {
                if (item is not JsonObject p || (p.ContainsKey("kind") ? Text(p["kind"]) : kind) != kind) throw new ManifestException("в списке выпуска неверная запись заплатки", "format");
                var patch = new PatchEntry(Sha(p["from"]), Sha(p["to"]), Size(p["size"]), kind); if (!targets.Contains(patch.ToSha256)) throw new ManifestException("заплатка ведёт к файлу, которого нет в выпуске", "format"); patches.Add(patch);
            }
        return new Manifest(product, channel, version, created, key, files, installer, patches, pack);
    }

    /// The path of a file inside the program folder: no way out and no drives.
    public static string SafeRelativePath(string text)
    {
        if (text.Length == 0 || text.Contains('\\') || text.Contains(':') || text.StartsWith('/') || text.Split('/').Any(p => p is "" or "." or "..")) throw new ManifestException($"в списке выпуска неверный путь файла: {Repr(text)}", "format");
        return text;
    }
}
