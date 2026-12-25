using System.Text.Json.Nodes;
namespace Kvn.Link;

public enum PairingStatus { Waiting, Compare, Paired, Failed }

/// One pairing, as a pure machine: it gets the frames of the other side and the person's word and says what to send. Two ways: six digits compared by the person on both devices, or the one-time secret of a QR code.
public sealed class LinkPairing
{
    readonly bool _caller; readonly string _me, _peer, _nonce; readonly Func<string, bool>? _takeQrSecret; string? _commit, _peerNonce; bool _iSaidYes, _peerSaidYes;
    public PairingStatus Status { get; private set; } = PairingStatus.Waiting;
    /// What the person compares; empty until both numbers are known.
    public string Digits { get; private set; } = "";
    public string Why { get; private set; } = "";

    /// `takeQrSecret`: the listener's check of a QR proof; it uses the secret up when the proof is right.
    public LinkPairing(bool caller, string myId, string peerId, Func<string, bool>? takeQrSecret = null, string? nonce = null) { _caller = caller; _me = myId; _peer = peerId; _takeQrSecret = takeQrSecret; _nonce = nonce ?? LinkCode.NewNonce(); }

    static JsonObject Say(string t, string? key = null, string? value = null) { var o = new JsonObject { ["t"] = t }; if (key is not null) o[key] = value; return o; }
    JsonObject? Fail(string why, bool tell = true) { if (Status is PairingStatus.Paired or PairingStatus.Failed) return null; Status = PairingStatus.Failed; Why = why; return tell ? Say("pair.no") : null; }

    /// The caller's first frame.
    public JsonObject Start(string? qrSecret = null)
    {
        if (!_caller) throw new InvalidOperationException("начинает тот, кто позвонил");
        if (qrSecret is null) return Say("pair.start", "commit", LinkCode.Commit(_nonce));
        _iSaidYes = true; return Say("pair.qr", "proof", LinkCode.QrProof(qrSecret, _me, _peer));
    }

    /// A frame of the other side; the answer to send, or null.
    public JsonObject? Handle(JsonObject m)
    {
        if (Status is PairingStatus.Paired or PairingStatus.Failed) return null;
        switch (m.Text("t"))
        {
            case "pair.start" when !_caller && _commit is null && m.Text("commit") is { Length: 64 } commit: _commit = commit; return Say("pair.nonce", "nonce", _nonce);
            case "pair.nonce" when _caller && !_iSaidYes && _peerNonce is null && LinkCode.IsNonce(m.Text("nonce")): _peerNonce = m.Text("nonce"); Show(); return Say("pair.reveal", "nonce", _nonce);
            case "pair.reveal" when !_caller && _commit is not null && _peerNonce is null && LinkCode.IsNonce(m.Text("nonce")):
                if (!LinkCode.Same(LinkCode.Commit(m.Text("nonce")!), _commit)) return Fail("устройство прислало другое число: возможно, в сети кто-то посередине");
                _peerNonce = m.Text("nonce"); Show(); return null;
            case "pair.qr" when !_caller && _commit is null:
                if (m.Text("proof") is not { } proof || _takeQrSecret?.Invoke(proof) != true) return Fail("код устарел или уже использован");
                Status = PairingStatus.Paired; return Say("pair.yes");
            // a yes before the digits are on the screen means nothing was compared
            case "pair.yes" when Status == PairingStatus.Compare || (_caller && _iSaidYes): _peerSaidYes = true; Settle(); return null;
            // called by a QR code: nobody was asked there, the code was too old or already used
            case "pair.no": return Fail(_iSaidYes && Digits.Length == 0 ? "код устарел или уже использован. Покажите на другом устройстве новый" : "на другом устройстве отказались", false);
            default: return Fail("непонятный ответ другого устройства");
        }
    }

    void Show() { Digits = _caller ? LinkCode.Digits(_me, _peer, _nonce, _peerNonce!) : LinkCode.Digits(_peer, _me, _peerNonce!, _nonce); Status = PairingStatus.Compare; }
    void Settle() { if (_iSaidYes && _peerSaidYes) Status = PairingStatus.Paired; }

    /// The person: «Совпадает».
    public JsonObject? Confirm() { if (Status != PairingStatus.Compare || _iSaidYes) return null; _iSaidYes = true; Settle(); return Say("pair.yes"); }
    /// The person: «Не совпадает», or the time is over.
    public JsonObject? Reject(string why = "сопряжение отменено") => Fail(why);
}

/// The one-time secret of the QR code on the screen.
public sealed class QrSecret(Func<DateTimeOffset>? now = null)
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(5); readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow); readonly object _lock = new(); string? _secret; DateTimeOffset _until;
    public string New() { lock (_lock) { _secret = LinkCode.NewNonce(); _until = _now() + Life; return _secret; } }
    public void Clear() { lock (_lock) _secret = null; }
    public bool Take(string proof, string callerId, string listenerId)
    {
        lock (_lock) { if (_secret is null || _now() >= _until || !LinkCode.Same(proof, LinkCode.QrProof(_secret, callerId, listenerId))) return false; _secret = null; return true; }
    }
}

/// Strangers get one pairing at a time, and after five failures in ten minutes none until the time is over.
public sealed class PairingGate(Func<DateTimeOffset>? now = null)
{
    public const int MaxFailures = 5; public static readonly TimeSpan Window = TimeSpan.FromMinutes(10), Limit = TimeSpan.FromMinutes(2);
    readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow); readonly Queue<DateTimeOffset> _failures = new(); readonly object _lock = new(); bool _busy;
    public bool TryEnter() { lock (_lock) { while (_failures.Count > 0 && _now() - _failures.Peek() >= Window) _failures.Dequeue(); if (_busy || _failures.Count >= MaxFailures) return false; return _busy = true; } }
    public void Leave(bool paired) { lock (_lock) { _busy = false; if (!paired) _failures.Enqueue(_now()); } }
}

/// What a peer may ask.
public static class LinkRights
{
    /// Reading the state is free for a paired device; everything else changes something here.
    public static readonly IReadOnlySet<string> Reading = new HashSet<string> { "state.get", "state.watch", "servers.list" };
    public static readonly IReadOnlySet<string> Commands = new HashSet<string> { "vpn.on", "vpn.off", "server.select", "ping.start", "share.set", "share.login", "hotspot.set", "hotspot.get" };
    /// Null = allowed, otherwise the error code of the answer: `unpaired`, `denied` (the person switched control off), `unknown`.
    public static string? Refusal(string method, bool paired, bool allowControl) =>
        !paired ? "unpaired" : Reading.Contains(method) ? null : !Commands.Contains(method) ? "unknown" : allowControl ? null : "denied";
}
