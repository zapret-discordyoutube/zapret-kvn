using System.Net.NetworkInformation;
namespace Kvn.Cores;

/// The PC's network adapters, read the way that survives one of them disappearing. Windows throws `NetworkInformationException` when an adapter goes away between the list and its properties (a VPN switching off, a phone unplugged, a hotspot):
/// one such adapter ended «Устройства» with a crash report (1.0.12, intake 2026-12-24), and in the network fingerprint it read as «no network at all».
public static class NetworkAdapters
{
    public static IReadOnlyList<NetworkInterface> All() { try { return NetworkInterface.GetAllNetworkInterfaces(); } catch (NetworkInformationException) { return Array.Empty<NetworkInterface>(); } }

    /// The addresses and gateways of one adapter; null when it is gone.
    public static IPInterfaceProperties? Properties(NetworkInterface adapter) => Read(adapter.GetIPProperties);

    /// Its IPv4 index; null when it is gone or has no IPv4.
    public static int? IPv4Index(NetworkInterface adapter) => Read(() => adapter.GetIPProperties().GetIPv4Properties()) is { } v4 ? v4.Index : null;

    public static T? Read<T>(Func<T?> read) where T : class { try { return read(); } catch (NetworkInformationException) { return null; } }
}
