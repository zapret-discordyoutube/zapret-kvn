using System.Security.Cryptography;
namespace Kvn.Services;

/// The permanent identifier of THIS installation that a subscription server may ask for (HWID): the panels with a device limit count devices by it. Made once from random bytes and kept in the data folder, so it
/// survives updates and restarts, differs between installations, and says nothing about the machine (no name, no hardware serial). The form is the one the panels accept (Latin letters and digits, 10-64 characters).
public static class DeviceIds
{
    /// The HWID of this installation; created on the first call.
    public static string Hwid(string dataDirectory)
    {
        var file = Path.Combine(dataDirectory, "hwid.txt");
        try
        {
            if (File.Exists(file)) { var kept = File.ReadAllText(file).Trim(); if (SubscriptionHttp.IsPanelCompatibleHwid(kept)) return kept; }
            var made = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            Directory.CreateDirectory(dataDirectory); File.WriteAllText(file, made); return made;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Environment.MachineName + "|kvn"))).ToLowerInvariant()[..32]; }   // the data folder cannot be written: a stable fallback of this run
    }
}
