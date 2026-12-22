using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Link;

/// The device link: the PC and the phone of one person control each other over the local network (owner 2026-12-22, docs/design/device-link.md). The Android twin is the module `device-link`; both hold to `shared/device-link-cases.json`.
public static class LinkProtocol
{
    public const string Magic = "kvn-link"; public const int Version = 1, Port = 47814, DiscoveryPort = 47815, MaxFrame = 1024 * 1024, MaxPacket = 512;

    /// One frame: 4 bytes of length (big-endian) and a JSON object. Null = the other side closed. A broken frame throws `InvalidDataException`: the connection cannot be trusted to be in step any more.
    public static async Task<JsonObject?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var head = new byte[4]; int got = await stream.ReadAtLeastAsync(head, 4, false, ct).ConfigureAwait(false);
        if (got == 0) return null; if (got < 4) throw new InvalidDataException("обрыв в начале сообщения");
        int length = BinaryPrimitives.ReadInt32BigEndian(head); if (length is < 2 or > MaxFrame) throw new InvalidDataException($"длина сообщения {length}");
        var body = new byte[length]; await stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        try { return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException("сообщение не объект"); }
        catch (JsonException e) { throw new InvalidDataException("сообщение не JSON", e); }
    }

    // names of servers are Russian: escaped as \uXXXX they would be three times as long on the wire
    static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Frame(JsonObject message)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString(Plain)); if (body.Length > MaxFrame) throw new InvalidDataException($"сообщение больше {MaxFrame} байт");
        var frame = new byte[body.Length + 4]; BinaryPrimitives.WriteInt32BigEndian(frame, body.Length); body.CopyTo(frame, 4); return frame;
    }

    /// A text field or null. A field of another type is no text: the peer's JSON is not trusted.
    public static string? Text(this JsonObject o, string key, int max = 200) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length <= max ? s : null;
    public static long? Number(this JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;
    public static bool Flag(this JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// A name shown to the person: one line, no control characters, at most 40 characters.
    public static string CleanName(string? name)
    {
        var text = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim(); return text.Length == 0 ? "Устройство" : text.Length > 40 ? text[..40].TrimEnd() : text;
    }
}

/// The key of this device. The id is the SHA-256 of its public key, the same bytes in .NET and in Java.
public static class LinkIdentity
{
    public static string IdOf(X509Certificate2 certificate) => Convert.ToHexString(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
    public static bool IsId(string? text) => text is { Length: 64 } && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// A new key as PKCS#12 bytes, to be kept in protected storage.
    public static byte[] Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); var request = new CertificateRequest("CN=kvn-link", key, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2126, 1, 1, 0, 0, 0, TimeSpan.Zero)); return made.Export(X509ContentType.Pfx);
    }
    public static X509Certificate2 Load(byte[] pfx) => X509CertificateLoader.LoadPkcs12(pfx, null);
}

/// The sums of the pairing (docs/design/device-link.md, «Pairing»).
public static class LinkCode
{
    static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
    static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    public static string NewNonce() => Hex(RandomNumberGenerator.GetBytes(16));
    public static bool IsNonce(string? text) => text is { Length: 32 } && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    public static string Commit(string nonce) => Hex(Hash("kvn-link commit 1\n" + nonce));

    /// The six digits both devices show, as «123 456».
    public static string Digits(string callerId, string listenerId, string callerNonce, string listenerNonce)
    {
        var sum = BinaryPrimitives.ReadUInt32BigEndian(Hash($"kvn-link code 1\n{callerId}\n{listenerId}\n{callerNonce}\n{listenerNonce}")) % 1_000_000; var text = sum.ToString("000000"); return text[..3] + " " + text[3..];
    }

    /// The caller knows the secret of the QR code and speaks to the device that showed it.
    public static string QrProof(string secret, string callerId, string listenerId) => Hex(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"kvn-link qr 1\n{callerId}\n{listenerId}")));
    public static bool Same(string? a, string b) => a is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
