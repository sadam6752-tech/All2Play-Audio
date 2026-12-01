using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace All2PlayAudio.Raop;

/// <summary>
/// SRP-6a client as HomeKit / AirPlay 2 uses it: 3072 bit group of RFC 5054, g = 5, SHA-512. For the transient
/// pairing the user is "Pair-Setup" and the password "3939".
/// </summary>
public sealed class SrpClient
{
    private const string PrimeHex =
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DDEF9519B3CD3A4" +
        "31B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7EDEE386BFB5A899FA5AE9F24117C4" +
        "B1FE649286651ECE45B3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F83655D23DCA3AD961C62F356208552BB9ED52907" +
        "7096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3BE39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BC" +
        "BF6955817183995497CEA956AE515D2261898FA051015728E5A8AAAC42DAD33170D04507A33A85521ABDF1CBA64ECFB850458DBEF0A8AE" +
        "A71575D060C7DB3970F85A6E1E4C7ABF5AE8CDB0933D71E8C94E04A25619DCEE3D2261AD2EE6BF12FFA06D98A0864D87602733EC86A645" +
        "21F2B18177B200CBBE117577A615D6C770988C0BAD946E208E24FA074E5AB3143DB5BFCE0FD108E4B82D120A93AD2CAFFFFFFFFFFFFFFFF";

    private static readonly byte[] NBytes = Convert.FromHexString(PrimeHex);
    private static readonly BigInteger N = FromBytes(NBytes);
    private static readonly BigInteger G = 5;
    private static readonly int Length = NBytes.Length; // 384

    private readonly string user;
    private readonly string password;
    private readonly BigInteger a;

    public byte[] PublicKey { get; }
    public byte[]? SessionKey { get; private set; }
    private byte[]? m1;

    public SrpClient(string user, string password)
    {
        this.user = user;
        this.password = password;
        a = FromBytes(RandomNumberGenerator.GetBytes(32));
        PublicKey = ToBytes(BigInteger.ModPow(G, a, N));
    }

    /// <summary>Computes the session key and the client proof from the salt and the public key of the device.</summary>
    public byte[] ComputeProof(byte[] salt, byte[] serverPublic)
    {
        var bigB = FromBytes(serverPublic);
        if (bigB % N == 0)
        {
            throw new CryptographicException("SRP: недопустимый ключ устройства");
        }
        var k = FromBytes(H(NBytes, Pad(ToBytes(G))));
        var u = FromBytes(H(Pad(PublicKey), Pad(serverPublic)));
        var x = FromBytes(H(salt, H(Encoding.UTF8.GetBytes($"{user}:{password}"))));
        var gx = BigInteger.ModPow(G, x, N);
        var baseValue = ((bigB - k * gx) % N + N) % N;
        var s = BigInteger.ModPow(baseValue, a + u * x, N);
        SessionKey = H(ToBytes(s));

        var hn = H(NBytes);
        var hg = H(ToBytes(G));
        var xor = new byte[hn.Length];
        for (int i = 0; i < xor.Length; i++)
        {
            xor[i] = (byte)(hn[i] ^ hg[i]);
        }
        m1 = H(xor, H(Encoding.UTF8.GetBytes(user)), salt, PublicKey, serverPublic, SessionKey);
        return m1;
    }

    public bool VerifyServerProof(byte[] m2) =>
        m1 != null && SessionKey != null && CryptographicOperations.FixedTimeEquals(H(PublicKey, m1, SessionKey), m2);

    private static byte[] H(params byte[][] parts)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        foreach (var p in parts)
        {
            sha.AppendData(p);
        }
        return sha.GetHashAndReset();
    }

    private static byte[] Pad(byte[] b)
    {
        if (b.Length >= Length)
        {
            return b;
        }
        var r = new byte[Length];
        b.CopyTo(r, Length - b.Length);
        return r;
    }

    private static BigInteger FromBytes(byte[] b) => new(b, isUnsigned: true, isBigEndian: true);
    private static byte[] ToBytes(BigInteger v) => v.ToByteArray(isUnsigned: true, isBigEndian: true);
}
