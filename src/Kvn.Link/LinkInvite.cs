using System.Net;
namespace Kvn.Link;

/// What the QR code of the PC holds: who it is, where it is, and the one-time secret. The phone reads it with `LinkInvite.parse`.
public static class LinkInvite
{
    /// No name in it: a long Russian one would not fit into the picture, and the device says its name itself when it is called.
    public static string Text(string id, string secret, int port, IEnumerable<IPAddress> addresses) => $"kvnlink://pair?id={id}&s={secret}&p={port}&a={string.Join(",", addresses.Take(3))}";
}

/// The ordinary QR code of a Wi-Fi network: the camera of every phone offers to join it.
public static class WifiCode
{
    static string Escape(string s) => string.Concat(s.Select(c => c is '\\' or ';' or ',' or ':' or '"' ? "\\" + c : c.ToString()));
    public static string Text(string network, string password) => $"WIFI:T:WPA;S:{Escape(network)};P:{Escape(password)};;";
}
