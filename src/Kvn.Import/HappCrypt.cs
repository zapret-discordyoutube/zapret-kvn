using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
namespace Kvn.Import;

public sealed class HappCryptException(string message, Exception? inner = null) : Exception(message, inner);

/// The decryption of `happ://crypt*` links of the Happ client (port of `importer/happ_crypt.py`). The container hides one string inside, usually a subscription URL. Five generations of the format:
/// `crypt` RSA-1024 PKCS#1 v1.5; `crypt2`..`crypt4` RSA-4096 PKCS#1 v1.5; `crypt5` RSA-4096 over ChaCha20-Poly1305 with byte permutations. In the first four the ciphertext is cut into blocks of the key's size, each is decrypted
/// separately and the results are joined; in the fifth the key is chosen by a marker taken from the payload itself. ChaCha20-Poly1305 is implemented here (RFC 8439): the system one is missing on part of the supported Windows 10 builds.
public static class HappCrypt
{
    static readonly (string Prefix, int Ordinal)[] Schemes = { ("happ://crypt5/", 4), ("happ://crypt4/", 3), ("happ://crypt3/", 2), ("happ://crypt2/", 1), ("happ://crypt/", 0) };   // longest prefix first: crypt5 must not be taken by crypt
    const int ChachaKeySize = 32, Crypt5NonceSize = 12, Crypt5SaltSize = 8, Crypt5SaltOffset = 14, MarkerSize = 4;

    public static bool IsHappCryptLink(string? value) { var lowered = (value ?? "").Trim().ToLowerInvariant(); return Schemes.Any(s => lowered.StartsWith(s.Prefix, StringComparison.Ordinal)); }

    /// (scheme name, plain text).
    public static (string Scheme, string Text) Decrypt(string? value)
    {
        var text = (value ?? "").Trim(); var lowered = text.ToLowerInvariant();
        foreach (var (prefix, ordinal) in Schemes)
        {
            if (!lowered.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var payload = text[prefix.Length..].Trim(); if (payload.Length == 0) throw new HappCryptException("Ссылка Happ не содержит зашифрованных данных");
            var scheme = prefix["happ://".Length..].TrimEnd('/');
            return ordinal == 4 ? (scheme, DecryptCrypt5(payload)) : (scheme, DecryptCrypt1To4(payload, ordinal));
        }
        throw new HappCryptException("Ссылка не является happ://crypt");
    }

    /// base64 that accepts the url-safe alphabet and a missing padding.
    static byte[] B64(string value)
    {
        var compact = Regex.Replace(value, @"\s", "").Replace('-', '+').Replace('_', '/').TrimEnd('=');
        try { return Convert.FromBase64String(compact + new string('=', (4 - compact.Length % 4) % 4)); }
        catch (FormatException e) { throw new HappCryptException("Повреждённые данные ссылки Happ (base64)", e); }
    }
    static byte[] B64(byte[] value) => B64(Encoding.Latin1.GetString(value));

    static RSA LoadPkcs1(string encoded) { var rsa = RSA.Create(); try { rsa.ImportRSAPrivateKey(Convert.FromBase64String(encoded), out _); return rsa; } catch (Exception e) when (e is CryptographicException or FormatException) { rsa.Dispose(); throw new HappCryptException("Ключ Happ повреждён", e); } }
    static RSA LoadPkcs8(string encoded) { var rsa = RSA.Create(); try { rsa.ImportPkcs8PrivateKey(Convert.FromBase64String(encoded), out _); return rsa; } catch (Exception e) when (e is CryptographicException or FormatException) { rsa.Dispose(); throw new HappCryptException("Ключ Happ повреждён", e); } }

    /// `AB` -> `BA` in every pair of bytes; its own inverse.
    static byte[] SwapPairs(byte[] data) { var b = (byte[])data.Clone(); for (int i = 0; i + 1 < b.Length; i += 2) (b[i], b[i + 1]) = (b[i + 1], b[i]); return b; }
    /// `ABCD` -> `CDAB` in every block of 4 bytes; a tail shorter than a block stays.
    static byte[] SwapBlockHalves(byte[] data) { var b = (byte[])data.Clone(); for (int i = 0; i < b.Length - b.Length % 4; i += 4) { (b[i], b[i + 2]) = (b[i + 2], b[i]); (b[i + 1], b[i + 3]) = (b[i + 3], b[i + 1]); } return b; }

    static string DecodeText(byte[] data)
    {
        try { return new UTF8Encoding(false, true).GetString(data).Trim(); }
        catch (DecoderFallbackException e) { throw new HappCryptException("Расшифрованные данные Happ не являются текстом", e); }
    }

    static string DecryptCrypt1To4(string payload, int ordinal)
    {
        using var key = LoadPkcs1(HappKeys.Crypt1To4[ordinal]); var ciphertext = B64(payload); int block = key.KeySize / 8;
        if (ciphertext.Length == 0 || ciphertext.Length % block != 0) throw new HappCryptException("Длина зашифрованных данных не кратна размеру ключа Happ");
        using var joined = new MemoryStream();
        for (int offset = 0; offset < ciphertext.Length; offset += block)
        {
            try { var chunk = key.Decrypt(ciphertext.AsSpan(offset, block).ToArray(), RSAEncryptionPadding.Pkcs1); joined.Write(chunk); }
            catch (CryptographicException e) { throw new HappCryptException("Ссылка зашифрована ключом Happ, которого нет в таблице", e); }
        }
        return DecodeText(joined.ToArray());
    }

    static bool IsDigit(byte[] data, int index) => index < data.Length && data[index] >= 48 && data[index] <= 57;

    static string DecryptCrypt5(string payload)
    {
        var swapped = SwapBlockHalves(Encoding.Latin1.GetBytes(payload.Where(c => c < 256).ToArray()));
        if (swapped.Length < MarkerSize * 2 + Crypt5NonceSize) throw new HappCryptException("Ссылка happ://crypt5 слишком короткая");
        var marker = Encoding.Latin1.GetString(swapped, 0, MarkerSize) + Encoding.Latin1.GetString(swapped, swapped.Length - MarkerSize, MarkerSize);
        if (!HappKeys.Crypt5.TryGetValue(marker, out var encodedKey)) throw new HappCryptException($"Ключ Happ для этой ссылки неизвестен (маркер {marker}). Скорее всего, ссылка выпущена более новой версией Happ");
        using var key = LoadPkcs8(encodedKey); var body = swapped[MarkerSize..^MarkerSize];
        // The layout of the body is told by the first byte after the nonce: a digit means legacy, anything else salted. The order of the attempts follows the guess, both are tried.
        bool saltedFirst = !IsDigit(body, Crypt5NonceSize); Exception? first = null;
        foreach (var salted in new[] { saltedFirst, !saltedFirst })
        {
            try { return DecryptCrypt5Body(body, key, salted); } catch (Exception e) when (e is HappCryptException or CryptographicException or ArgumentException or OverflowException or FormatException) { first ??= e; }
        }
        throw new HappCryptException("Не удалось расшифровать ссылку happ://crypt5", first);
    }

    static string DecryptCrypt5Body(byte[] body, RSA key, bool salted)
    {
        if (body.Length < Crypt5NonceSize) throw new HappCryptException("Тело happ://crypt5 обрезано");
        var nonce = body[..Crypt5NonceSize]; byte[] salt; int cursor;
        if (salted) { if (body.Length < Crypt5SaltOffset) throw new HappCryptException("Тело happ://crypt5 обрезано"); salt = body[Crypt5SaltOffset..Math.Min(body.Length, Crypt5SaltOffset + Crypt5SaltSize)]; cursor = Crypt5SaltOffset + Crypt5SaltSize; }
        else { salt = Array.Empty<byte>(); cursor = Crypt5NonceSize; }
        int lengthEnd = cursor; while (IsDigit(body, lengthEnd)) lengthEnd++;
        if (lengthEnd == cursor) throw new HappCryptException("В теле happ://crypt5 нет длины сегмента");
        int segmentLength = int.Parse(Encoding.ASCII.GetString(body, cursor, lengthEnd - cursor));
        // The separator byte is arbitrary: it is skipped by position, not compared.
        var packed = body[Math.Min(lengthEnd, body.Length)..];
        if (packed.Length == 0 || segmentLength > packed.Length - 1) throw new HappCryptException("Тело happ://crypt5 обрезано");
        var segment = packed[1..(1 + segmentLength)]; var rsaCiphertext = packed[(1 + segmentLength)..];
        var chachaKey = B64(SwapPairs(key.Decrypt(B64(rsaCiphertext), RSAEncryptionPadding.Pkcs1)));
        if (chachaKey.Length != ChachaKeySize) throw new HappCryptException("Ключ ChaCha20 в ссылке happ://crypt5 имеет неверный размер");
        if (salt.Length > 0) for (int i = 0; i < chachaKey.Length; i++) chachaKey[i] ^= salt[i % salt.Length];
        var sealedBytes = B64(Encoding.Latin1.GetString(segment)); byte[] opened;
        try { opened = ChaCha20Poly1305Open(chachaKey, nonce, sealedBytes); }
        catch (CryptographicException e) { throw new HappCryptException("Проверка целостности ссылки happ://crypt5 не прошла", e); }
        return DecodeText(B64(SwapPairs(opened)));
    }

    // ---- ChaCha20-Poly1305 (RFC 8439), decryption only ----
    static uint Rotl(uint v, int n) => (v << n) | (v >> (32 - n));
    static void QuarterRound(uint[] s, int a, int b, int c, int d)
    {
        s[a] += s[b]; s[d] = Rotl(s[d] ^ s[a], 16); s[c] += s[d]; s[b] = Rotl(s[b] ^ s[c], 12);
        s[a] += s[b]; s[d] = Rotl(s[d] ^ s[a], 8); s[c] += s[d]; s[b] = Rotl(s[b] ^ s[c], 7);
    }
    public static byte[] ChaChaBlock(byte[] key, uint counter, byte[] nonce)
    {
        var state = new uint[16]; state[0] = 0x61707865; state[1] = 0x3320646e; state[2] = 0x79622d32; state[3] = 0x6b206574;
        for (int i = 0; i < 8; i++) state[4 + i] = BitConverter.ToUInt32(key, i * 4);
        state[12] = counter; for (int i = 0; i < 3; i++) state[13 + i] = BitConverter.ToUInt32(nonce, i * 4);
        var working = (uint[])state.Clone();
        for (int i = 0; i < 10; i++) { QuarterRound(working, 0, 4, 8, 12); QuarterRound(working, 1, 5, 9, 13); QuarterRound(working, 2, 6, 10, 14); QuarterRound(working, 3, 7, 11, 15); QuarterRound(working, 0, 5, 10, 15); QuarterRound(working, 1, 6, 11, 12); QuarterRound(working, 2, 7, 8, 13); QuarterRound(working, 3, 4, 9, 14); }
        var block = new byte[64]; for (int i = 0; i < 16; i++) BitConverter.GetBytes(working[i] + state[i]).CopyTo(block, i * 4); return block;
    }
    public static byte[] ChaChaXor(byte[] key, uint counter, byte[] nonce, byte[] data)
    {
        var result = new byte[data.Length];
        for (int offset = 0; offset < data.Length; offset += 64, counter++) { var block = ChaChaBlock(key, counter, nonce); int n = Math.Min(64, data.Length - offset); for (int i = 0; i < n; i++) result[offset + i] = (byte)(data[offset + i] ^ block[i]); }
        return result;
    }
    public static byte[] Poly1305(byte[] key, byte[] message)
    {
        var r = new BigInteger(key.AsSpan(0, 16), isUnsigned: true) & BigInteger.Parse("0ffffffc0ffffffc0ffffffc0fffffff", System.Globalization.NumberStyles.HexNumber); var s = new BigInteger(key.AsSpan(16, 16), isUnsigned: true);
        var p = (BigInteger.One << 130) - 5; var acc = BigInteger.Zero;
        for (int i = 0; i < message.Length; i += 16)
        {
            int n = Math.Min(16, message.Length - i); var chunk = new byte[n + 1]; Array.Copy(message, i, chunk, 0, n); chunk[n] = 1;
            acc = (acc + new BigInteger(chunk, isUnsigned: true)) * r % p;
        }
        var tag = (acc + s) & ((BigInteger.One << 128) - 1); var bytes = tag.ToByteArray(isUnsigned: true); var result = new byte[16]; Array.Copy(bytes, result, Math.Min(16, bytes.Length)); return result;
    }
    /// `sealedBytes` = ciphertext followed by the 16-byte tag; no associated data. Throws CryptographicException when the tag does not match.
    public static byte[] ChaCha20Poly1305Open(byte[] key, byte[] nonce, byte[] sealedBytes)
    {
        if (sealedBytes.Length < 16) throw new CryptographicException("short");
        var ciphertext = sealedBytes[..^16]; var tag = sealedBytes[^16..];
        var polyKey = ChaChaBlock(key, 0, nonce)[..32]; int pad = (16 - ciphertext.Length % 16) % 16;
        var mac = new byte[ciphertext.Length + pad + 16]; Array.Copy(ciphertext, mac, ciphertext.Length); BitConverter.GetBytes((ulong)0).CopyTo(mac, ciphertext.Length + pad); BitConverter.GetBytes((ulong)ciphertext.Length).CopyTo(mac, ciphertext.Length + pad + 8);
        if (!CryptographicOperations.FixedTimeEquals(Poly1305(polyKey, mac), tag)) throw new CryptographicException("tag");
        return ChaChaXor(key, 1, nonce, ciphertext);
    }
}
