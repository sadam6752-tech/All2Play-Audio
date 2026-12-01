using System.Security.Cryptography;

namespace All2PlayAudio.Raop;

/// <summary>
/// The public half of the AirPort Express key (public since 2011, used by every open AirPlay 1 implementation).
/// A sender wraps its AES session key with it.
/// </summary>
public static class RaopCrypto
{
    private const string AirportPublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEA59dE8qLieItsH1WgjrcF
        RKj6eUWqi+bGLOX1HL3U3GhC/j0Qg90u3sG/1CUtwC5vOYvfDmFI6oSFXi5ELabW
        JmT2dKHzBJKa3k9ok+8t9ucRqMd6DZHJ2YCCLlDRKSKv6kDqnw4UwPdpOMXziC/A
        Mj3Z/lUVX1G7WSHCAWKf1zNS1eLvqr+boEjXuBOitnZ/bDzPHrTOZz0Dew0uowxf
        /+sG+NCK3eQJVxqcaJ/vEHKIVd2M+5qL71yJQ+87X6oV3eaYvt3zWZYD6z5vYTcr
        tij2VZ9Zmni/UAaHqn9JdsBWLUEpVviYnhimNVvYFZeCXg/IdTQ+x4IRdiXNv5hE
        ewIDAQAB
        -----END PUBLIC KEY-----
        """;

    /// <summary>RSA-OAEP (SHA-1) wrapped AES key for <c>a=rsaaeskey</c>.</summary>
    public static string WrapAesKey(byte[] key)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(AirportPublicKey);
        return Base64NoPad(rsa.Encrypt(key, RSAEncryptionPadding.OaepSHA1));
    }

    public static string Base64NoPad(byte[] data) => Convert.ToBase64String(data).TrimEnd('=');
}

/// <summary>AES-128-CBC with the session IV for every packet; only whole 16 byte blocks are encrypted.</summary>
public sealed class PayloadCipher : IDisposable
{
    private readonly Aes aes;
    private readonly byte[] iv;

    public PayloadCipher(byte[] key, byte[] iv)
    {
        aes = Aes.Create();
        aes.Key = key;
        this.iv = iv;
    }

    public byte[] Encrypt(byte[] frame)
    {
        var result = (byte[])frame.Clone();
        int n = frame.Length & ~15;
        if (n > 0)
        {
            aes.EncryptCbc(frame.AsSpan(0, n), iv, result.AsSpan(0, n), PaddingMode.None);
        }
        return result;
    }

    public void Dispose() => aes.Dispose();
}
