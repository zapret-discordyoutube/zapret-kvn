using System.Numerics;
using System.Security.Cryptography;
namespace Kvn.Services.Updates;

/// Ed25519 (RFC 8032) in managed code (port of `zapret_update/ed25519.py`): the platform has none. Verification of public data needs no protection against timing leaks; signing is done only on the build machine.
public static class Ed25519
{
    static readonly BigInteger P = BigInteger.Pow(2, 255) - 19, Q = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493");
    static BigInteger Mod(BigInteger v) { var r = v % P; return r.Sign < 0 ? r + P : r; }
    static readonly BigInteger D = Mod(-121665 * BigInteger.ModPow(121666, P - 2, P)), I = BigInteger.ModPow(2, (P - 1) / 4, P);
    static BigInteger Inv(BigInteger x) => BigInteger.ModPow(Mod(x), P - 2, P);
    static BigInteger RecoverX(BigInteger y)
    {
        var xx = Mod((y * y - 1) * Inv(D * y * y + 1)); var x = BigInteger.ModPow(xx, (P + 3) / 8, P);
        if (Mod(x * x - xx) != 0) x = Mod(x * I);
        if (!x.IsEven) x = P - x; return x;
    }
    static readonly BigInteger BaseY = Mod(4 * Inv(5));
    static readonly (BigInteger X, BigInteger Y) Base = (RecoverX(BaseY), BaseY), Identity = (0, 1);
    static bool OnCurve((BigInteger X, BigInteger Y) pt) => Mod(-pt.X * pt.X + pt.Y * pt.Y - 1 - D * pt.X * pt.X * pt.Y * pt.Y) == 0;
    static BigInteger Le(ReadOnlySpan<byte> b) => new(b, isUnsigned: true, isBigEndian: false);
    static (BigInteger X, BigInteger Y) Decode(byte[] enc)
    {
        var y = Le(enc) & ((BigInteger.One << 255) - 1); int sign = enc[31] >> 7;
        if (y >= P) throw new ArgumentException("bad Ed25519 point");
        var x = RecoverX(y); if ((x.IsEven ? 0 : 1) != sign) x = P - x;
        var pt = (x, y); if (!OnCurve(pt)) throw new ArgumentException("bad Ed25519 point"); return pt;
    }
    static byte[] Encode((BigInteger X, BigInteger Y) pt)
    {
        var bytes = Mod(pt.Y).ToByteArray(isUnsigned: true, isBigEndian: false); var enc = new byte[32]; Array.Copy(bytes, enc, Math.Min(32, bytes.Length)); if (!pt.X.IsEven) enc[31] |= 0x80; return enc;
    }
    static (BigInteger X, BigInteger Y) Add((BigInteger X, BigInteger Y) l, (BigInteger X, BigInteger Y) r)
    {
        var xyxy = l.X * r.X * l.Y * r.Y; return (Mod((l.X * r.Y + r.X * l.Y) * Inv(1 + D * xyxy)), Mod((l.Y * r.Y + l.X * r.X) * Inv(1 - D * xyxy)));
    }
    static (BigInteger X, BigInteger Y) Mul((BigInteger X, BigInteger Y) pt, BigInteger scalar)
    {
        var result = Identity; var addend = pt;
        while (scalar > 0) { if (!scalar.IsEven) result = Add(result, addend); addend = Add(addend, addend); scalar >>= 1; }
        return result;
    }
    static BigInteger Hash(params byte[][] parts) => Le(SHA512.HashData(parts.SelectMany(p => p).ToArray())) % Q;

    public static bool Verify(byte[] publicKey, byte[] signature, byte[] message)
    {
        try
        {
            if (publicKey.Length != 32 || signature.Length != 64) return false;
            var rEncoded = signature[..32]; var s = Le(signature.AsSpan(32)); if (s >= Q) return false;
            var publicPoint = Decode(publicKey); var rPoint = Decode(rEncoded); var h = Hash(rEncoded, publicKey, message);
            return Encode(Mul(Base, s)).SequenceEqual(Encode(Add(rPoint, Mul(publicPoint, h))));
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException) { return false; }
    }

    static (BigInteger Scalar, byte[] Prefix) Clamped(byte[] seed)
    {
        var digest = SHA512.HashData(seed); var scalar = Le(digest.AsSpan(0, 32)); scalar &= (BigInteger.One << 254) - 8; scalar |= BigInteger.One << 254; return (scalar, digest[32..]);
    }
    public static byte[] PublicKeyFromSeed(byte[] seed) { if (seed.Length != 32) throw new ArgumentException("seed must be 32 bytes"); return Encode(Mul(Base, Clamped(seed).Scalar)); }
    public static byte[] Sign(byte[] seed, byte[] message)
    {
        if (seed.Length != 32) throw new ArgumentException("seed must be 32 bytes");
        var (scalar, prefix) = Clamped(seed); var publicKey = Encode(Mul(Base, scalar)); var r = Hash(prefix, message); var rEncoded = Encode(Mul(Base, r)); var h = Hash(rEncoded, publicKey, message);
        var s = ((r + h * scalar) % Q).ToByteArray(isUnsigned: true, isBigEndian: false); var sig = new byte[64]; Array.Copy(rEncoded, sig, 32); Array.Copy(s, 0, sig, 32, Math.Min(32, s.Length)); return sig;
    }
}
