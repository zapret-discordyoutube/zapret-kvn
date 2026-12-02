using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Kvn.Services.Migration;

/// The state file asks for a data password and none (or a wrong one) was given.
public sealed class PythonStatePasswordException(string message) : Exception(message);
/// The file is not a state file of the Python app, or it is damaged.
public sealed class PythonStateFormatException(string message) : Exception(message);

/// Reads `data/state.enc` of the Python app (`xray_fluent/profiles/storage.py`, `platform/windows/security.py`), which has three forms (corrected 2026-12-01 against the real loader and a real file; the design note said everything was DPAPI):
///  1. plain JSON (the default: the text starts with `{`);
///  2. `XFENC1:<salt base64>:<Fernet token>` when the person set a data password: key = PBKDF2-SHA256 (480 000 rounds, 16-byte salt, 32 bytes) as urlsafe base64, Fernet = AES-128-CBC + HMAC-SHA256;
///  3. a legacy base64 DPAPI blob with the entropy `xray-fluent` (current user only).
/// Nothing is written and nothing is deleted: the file is only read.
public static class PythonStateReader
{
    public const string EncryptedPrefix = "XFENC1";
    const int Pbkdf2Rounds = 480_000;

    public static JsonObject Read(string path, string passphrase = "") => Parse(File.ReadAllText(path, Encoding.UTF8), passphrase);

    public static bool NeedsPassword(string text) => text.TrimStart().StartsWith(EncryptedPrefix + ":", StringComparison.Ordinal);

    public static JsonObject Parse(string text, string passphrase = "")
    {
        text = text.Trim(); if (text.Length == 0) throw new PythonStateFormatException("файл пустой");
        string json;
        if (text.StartsWith('{')) json = text;
        else if (text.StartsWith(EncryptedPrefix + ":", StringComparison.Ordinal))
        {
            if (passphrase.Length == 0) throw new PythonStatePasswordException("данные защищены паролем");
            json = Encoding.UTF8.GetString(DecryptWithPassphrase(text, passphrase));
        }
        else
        {
            try { json = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text), Encoding.ASCII.GetBytes("xray-fluent"), DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (e is FormatException or CryptographicException) { throw new PythonStateFormatException("это не файл состояния прежнего приложения"); }
        }
        try { return JsonNode.Parse(json) as JsonObject ?? throw new PythonStateFormatException("в файле не объект JSON"); }
        catch (JsonException) { throw new PythonStateFormatException("файл состояния повреждён"); }
    }

    /// `decrypt_with_passphrase`: the key comes from the password and the salt, the token is a Fernet token.
    public static byte[] DecryptWithPassphrase(string encrypted, string passphrase)
    {
        var parts = encrypted.Split(':', 3); if (parts.Length != 3 || parts[0] != EncryptedPrefix) throw new PythonStateFormatException("неверный формат шифрования");
        byte[] salt; try { salt = Convert.FromBase64String(parts[1]); } catch (FormatException) { throw new PythonStateFormatException("неверная соль"); }
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, Pbkdf2Rounds, HashAlgorithmName.SHA256, 32);
        return FernetDecrypt(parts[2], key);
    }

    /// A Fernet token: version 0x80, 8-byte time, 16-byte IV, AES-128-CBC ciphertext, 32-byte HMAC-SHA256 of everything before it. The first 16 key bytes sign, the last 16 encrypt.
    public static byte[] FernetDecrypt(string token, byte[] key32)
    {
        byte[] raw; try { raw = Base64Url(token); } catch (FormatException) { throw new PythonStateFormatException("повреждённый токен"); }
        if (raw.Length < 1 + 8 + 16 + 16 + 32 || raw[0] != 0x80) throw new PythonStateFormatException("повреждённый токен");
        var signing = key32[..16]; var encryption = key32[16..];
        var mac = HMACSHA256.HashData(signing, raw.AsSpan(0, raw.Length - 32));
        if (!CryptographicOperations.FixedTimeEquals(mac, raw.AsSpan(raw.Length - 32))) throw new PythonStatePasswordException("неверный пароль или повреждённые данные");
        using var aes = Aes.Create(); aes.Key = encryption; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
        return aes.DecryptCbc(raw.AsSpan(9 + 16, raw.Length - 32 - 9 - 16), raw.AsSpan(9, 16), PaddingMode.PKCS7);
    }

    static byte[] Base64Url(string s) { s = s.Replace('-', '+').Replace('_', '/'); s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='); return Convert.FromBase64String(s); }
}
