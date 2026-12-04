using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Kvn.Services;

/// One encrypted file for everything that holds secrets (subscription URLs, server links, keys). Windows DPAPI, current user: another user or machine
/// cannot read it, and it is never written in plain text, never logged. Writes are atomic (temp file + replace), so a crash cannot leave half a state.
public sealed class StateStore(string path)
{
    static readonly byte[] Entropy = Encoding.ASCII.GetBytes("zapret-kvn-next/state/1");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public T Load<T>() where T : new()
    {
        if (!File.Exists(path)) return new T();
        try { return JsonSerializer.Deserialize<T>(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser)), Json) ?? new T(); }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException)
        {
            // Unreadable (another user, damaged): keep the file for inspection, start empty rather than crash at launch.
            try { File.Move(path, path + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); } catch (IOException) { }
            return new T();
        }
    }

    public void Save<T>(T state) => Write(Serialize(state));
    /// The two halves of `Save`, for a caller that must hold its lock only while the state is read (`Library`): the JSON under the lock, the encryption and the disk outside it.
    public static byte[] Serialize<T>(T state) => JsonSerializer.SerializeToUtf8Bytes(state, Json);
    public void Write(byte[] json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var blob = ProtectedData.Protect(json, Entropy, DataProtectionScope.CurrentUser);
        var tmp = path + ".tmp"; File.WriteAllBytes(tmp, blob);
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }
}
