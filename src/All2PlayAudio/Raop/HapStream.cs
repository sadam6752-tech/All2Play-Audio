using System.Buffers.Binary;
using System.Security.Cryptography;

namespace All2PlayAudio.Raop;

/// <summary>
/// The encrypted RTSP channel after pairing: blocks of at most 1024 bytes, each sent as 2 byte length (little
/// endian, also the AAD) + ChaCha20-Poly1305 ciphertext + 16 byte tag; nonce = 4 zero bytes + 64 bit counter (LE).
/// </summary>
public sealed class HapStream : Stream
{
    private const int MaxBlock = 1024;
    private readonly Stream inner;
    private readonly ChaCha20Poly1305 writer;
    private readonly ChaCha20Poly1305 reader;
    private ulong writeCounter;
    private ulong readCounter;
    private byte[] plain = [];
    private int plainPos;

    public HapStream(Stream inner, byte[] writeKey, byte[] readKey)
    {
        this.inner = inner;
        writer = new ChaCha20Poly1305(writeKey);
        reader = new ChaCha20Poly1305(readKey);
    }

    private static byte[] Nonce(ulong counter)
    {
        var n = new byte[12];
        BinaryPrimitives.WriteUInt64LittleEndian(n.AsSpan(4), counter);
        return n;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        while (count > 0)
        {
            int n = Math.Min(MaxBlock, count);
            var frame = new byte[2 + n + 16];
            BinaryPrimitives.WriteUInt16LittleEndian(frame, (ushort)n);
            writer.Encrypt(Nonce(writeCounter++), buffer.AsSpan(offset, n), frame.AsSpan(2, n), frame.AsSpan(2 + n, 16), frame.AsSpan(0, 2));
            inner.Write(frame);
            offset += n;
            count -= n;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (plainPos >= plain.Length)
        {
            var head = new byte[2];
            inner.ReadExactly(head);
            int n = BinaryPrimitives.ReadUInt16LittleEndian(head);
            var body = new byte[n + 16];
            inner.ReadExactly(body);
            plain = new byte[n];
            reader.Decrypt(Nonce(readCounter++), body.AsSpan(0, n), body.AsSpan(n, 16), plain, head);
            plainPos = 0;
        }
        int c = Math.Min(count, plain.Length - plainPos);
        Array.Copy(plain, plainPos, buffer, offset, c);
        plainPos += c;
        return c;
    }

    public override void Flush() => inner.Flush();
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            writer.Dispose();
            reader.Dispose();
        }
        base.Dispose(disposing);
    }
}
