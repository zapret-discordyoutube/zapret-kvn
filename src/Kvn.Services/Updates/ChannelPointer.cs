using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
namespace Kvn.Services.Updates;

/// What a client does with a pointer it has just read.
public enum PointerVerdict
{
    /// The installed version is the newest of the channel (or newer): nothing to do.
    UpToDate,
    /// A newer version, and this install is inside the rollout share: fetch the signed list and offer it.
    Offer,
    /// The installed version is withdrawn and the pointer names a newer one: move off it, whatever the rollout says.
    MoveOffWithdrawn,
    /// A newer version exists but this install's share has not been reached yet: ask again later (the pointer's `rollout` grows).
    NotInRollout,
    /// The pointer is older than one already seen (a stale mirror, a replayed file): ignore it.
    OlderPointer,
}

/// The channel pointer of the update system v2 (docs/design/update-system-v2.md): one small signed file per channel (`dev.json`, `stable.json`) that names the newest version, the hosts that hold its files, the versions that must not stay installed and the share of
/// installs it is offered to. It replaces the reading of a host's release LIST (60 requests an hour, ordering by commit date). The pointer only says which release and where: the signed list (`update-manifest.json`) still decides what is believed, file by file.
public sealed record ChannelPointer(string Product, string Channel, string Version, long Issued, string ManifestName, IReadOnlyList<string> Mirrors, IReadOnlyList<string> Withdrawn, int Rollout, string Key, string NotesName = "", string NotesSha256 = "")
{
    public const int Schema = 1, MaxBytes = 64 * 1024;

    /// Read a pointer: the signature over the BYTES must come from a trusted key, the key must be the one the pointer names, the product and channel must be the ones this client follows, and every field must have the exact shape.
    public static ChannelPointer LoadSigned(byte[] raw, string signature, IReadOnlyDictionary<string, byte[]> trusted, string product, string channel)
    {
        if (raw.Length > MaxBytes) throw new ManifestException("указатель канала слишком велик", "format");
        var keyId = ReleaseManifest.SigningKeyId(raw, signature, trusted); JsonNode? payload;
        try { payload = JsonNode.Parse(new UTF8Encoding(false, true).GetString(raw)); } catch (Exception e) when (e is System.Text.Json.JsonException or DecoderFallbackException) { throw new ManifestException($"указатель канала не читается: {e.Message}", "format"); }
        if (payload is not JsonObject o) throw new ManifestException("указатель канала не объект", "format");
        if (Int(o["schema"]) != Schema) throw new ManifestException("указатель канала другой схемы", "format");
        var p = new ChannelPointer(Str(o["product"]), Str(o["channel"]), VersionField(o["version"]), Int(o["issued"]), Str(o["manifest"]), Strings(o["mirrors"], mirror: true), Versions(o["withdrawn"]), (int)Int(o["rollout"]), Str(o["key"]), NotesName: OptStr(o["notes"]), NotesSha256: OptStr(o["notes_sha256"]));
        if (p.Key != keyId) throw new ManifestException("указатель канала подписан не тем ключом, что в нём назван", "key");
        if (p.Product != product || p.Channel != channel) throw new ManifestException($"указатель для {p.Product}/{p.Channel}, а нужен {product}/{channel}", "product");
        if (p.ManifestName != ReleaseManifest.ManifestName) throw new ManifestException("указатель называет чужой файл списка", "format");
        if (p.Issued <= 0) throw new ManifestException("в указателе неверное время выпуска", "format");
        if (p.Rollout is < 0 or > 100) throw new ManifestException("в указателе неверная доля раздачи", "format");
        if ((p.NotesName.Length == 0) != (p.NotesSha256.Length == 0) || (p.NotesSha256.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(p.NotesSha256, @"\A[0-9a-f]{64}\z"))) throw new ManifestException("в указателе неверно описаны заметки о выпуске", "format");
        if (p.Mirrors.Count == 0) throw new ManifestException("в указателе нет ни одного хранилища файлов", "format");
        return p;
    }

    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : throw new ManifestException("в указателе канала пропущено текстовое поле", "format");
    static string OptStr(JsonNode? n) => n is null ? "" : Str(n);
    static long Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : throw new ManifestException("в указателе канала пропущено число", "format");
    static string VersionField(JsonNode? n) { var s = Str(n); ReleaseManifest.VersionKey(s); return s; }
    static IReadOnlyList<string> Versions(JsonNode? n) => n is JsonArray a ? a.Select(VersionField).ToList() : throw new ManifestException("в указателе канала нет списка отозванных версий", "format");
    static IReadOnlyList<string> Strings(JsonNode? n, bool mirror) => n is JsonArray a ? a.Select(x => { var s = Str(x); if (mirror && (!s.StartsWith("https://", StringComparison.Ordinal) || !s.EndsWith('/') || !Uri.TryCreate(s, UriKind.Absolute, out _))) throw new ManifestException("адрес хранилища в указателе неверен", "format"); return s; }).ToList() : throw new ManifestException("в указателе канала нет списка хранилищ", "format");

    /// The share (0..99) this install falls into for a version: a hash of the install id and the version, so a release reaches the same install the same way every time it asks, and another release shuffles who comes first.
    public static int Bucket(string installId, string version) => (int)(BitConverter.ToUInt32(SHA256.HashData(Encoding.UTF8.GetBytes(installId + "|" + version)), 0) % 100);

    /// Pure decision: no network, no clock. `lastSeenIssued` is the newest `issued` this install has accepted (0 for none).
    public PointerVerdict Decide(string installed, long lastSeenIssued, string installId)
    {
        if (Issued < lastSeenIssued) return PointerVerdict.OlderPointer;
        if (ReleaseManifest.CompareVersions(Version, installed) <= 0) return PointerVerdict.UpToDate;
        if (Withdrawn.Any(w => ReleaseManifest.CompareVersions(w, installed) == 0)) return PointerVerdict.MoveOffWithdrawn;
        return Bucket(installId, Version) < Rollout ? PointerVerdict.Offer : PointerVerdict.NotInRollout;
    }
}
