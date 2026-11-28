using System.Numerics;
using System.Security.Cryptography;
namespace Kvn.Cores;

/// Curve25519 scalar multiplication (RFC 7748), for the WireGuard key of a new WARP account: the BCL has no X25519. A Montgomery ladder over BigInteger: the
/// key is made once per account, so speed does not matter, and the result is checked against the RFC's vectors and against Python's `cryptography`.
public static class X25519
{
    static readonly BigInteger P = BigInteger.Pow(2, 255) - 19, A24 = 121665;
    public static byte[] NewPrivateKey() => RandomNumberGenerator.GetBytes(32);

    public static byte[] PublicKey(byte[] privateKey) { var basePoint = new byte[32]; basePoint[0] = 9; return ScalarMult(privateKey, basePoint); }

    public static byte[] ScalarMult(byte[] scalar, byte[] point)
    {
        if (scalar.Length != 32 || point.Length != 32) throw new ArgumentException("X25519 takes 32 bytes");
        var k = (byte[])scalar.Clone(); k[0] &= 248; k[31] &= 127; k[31] |= 64;
        var u = (byte[])point.Clone(); u[31] &= 127;   // the top bit of u is ignored
        BigInteger x1 = new(u, isUnsigned: true), x2 = 1, z2 = 0, x3 = x1, z3 = 1; int swap = 0;
        for (int t = 254; t >= 0; t--)
        {
            int bit = (k[t >> 3] >> (t & 7)) & 1; swap ^= bit;
            if (swap == 1) { (x2, x3) = (x3, x2); (z2, z3) = (z3, z2); }
            swap = bit;
            var a = (x2 + z2) % P; var aa = a * a % P; var b = ((x2 - z2) % P + P) % P; var bb = b * b % P; var e = ((aa - bb) % P + P) % P;
            var c = (x3 + z3) % P; var d = ((x3 - z3) % P + P) % P; var da = d * a % P; var cb = c * b % P;
            x3 = Square((da + cb) % P); z3 = x1 * Square(((da - cb) % P + P) % P) % P; x2 = aa * bb % P; z2 = e * ((aa + A24 * e) % P) % P;
        }
        if (swap == 1) { (x2, x3) = (x3, x2); (z2, z3) = (z3, z2); }
        var result = x2 * BigInteger.ModPow(z2, P - 2, P) % P; var bytes = result.ToByteArray(isUnsigned: true, isBigEndian: false); var padded = new byte[32]; Array.Copy(bytes, padded, Math.Min(32, bytes.Length)); return padded;
    }
    static BigInteger Square(BigInteger v) => v * v % P;
}
