namespace Kvn.Domain;

/// The native core that owns a protocol (owner decision 2026-11-04). sing-box is the gasket, never a protocol owner
/// when a native core exists. Port of `application/protocol_core.py`; no capability probes, no fallback between implementations.
public enum ProtocolCore { SingBox, Xray, Hysteria, Amnezia, Naive }

/// What the ownership rule needs from a node: its URI scheme and the two outbound keys it looks at (Xray `protocol`, sing-box `type`).
public sealed record NodeInfo(string Scheme, string? OutboundProtocol = null, string? OutboundType = null);

public static class ProtocolOwner
{
    public static ProtocolCore Of(NodeInfo node)
    {
        string protocol = (node.OutboundProtocol ?? node.OutboundType ?? node.Scheme ?? "").ToLowerInvariant();
        if (protocol == "vless") return ProtocolCore.Xray;
        // VMess and Trojan are native Xray protocols (owner decision 2026-11-16). A raw sing-box outbound (a "type" key, no Xray
        // "protocol" key) is the user's own sing-box JSON and stays with sing-box.
        if (protocol is "vmess" or "trojan" && node.OutboundProtocol != null) return ProtocolCore.Xray;
        // NaiveProxy keys run on the stock naive client, never on sing-box (owner decision 2026-11-27).
        if (protocol == "naive") return ProtocolCore.Naive;
        if (protocol is "wireguard" or "awg") return ProtocolCore.Amnezia;
        // The official v2 client cannot consume Hysteria v1 configurations.
        if (protocol is "hy2" or "hysteria2") return ProtocolCore.Hysteria;
        return ProtocolCore.SingBox;
    }
}
