using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace All2PlayAudio.Discovery;

public enum DnsType : ushort
{
    A = 1,
    Ptr = 12,
    Txt = 16,
    Srv = 33,
}

public sealed class DnsRecord
{
    public required string Name { get; init; }
    public DnsType Type { get; init; }
    public uint Ttl { get; init; }
    public string? Target { get; init; }   // PTR target, SRV target
    public int Port { get; init; }          // SRV
    public IPAddress? Address { get; init; } // A
    public List<string> Texts { get; init; } = []; // TXT
}

/// <summary>Builds mDNS queries and reads the records of answers (with name compression).</summary>
public static class DnsMessage
{
    public static byte[] Query(params (string Name, DnsType Type)[] questions)
    {
        var ms = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        header.Clear();
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], (ushort)questions.Length);
        ms.Write(header);
        Span<byte> tail = stackalloc byte[4];
        foreach (var (name, type) in questions)
        {
            foreach (var label in name.TrimEnd('.').Split('.'))
            {
                var bytes = Encoding.UTF8.GetBytes(label);
                ms.WriteByte((byte)bytes.Length);
                ms.Write(bytes);
            }
            ms.WriteByte(0);
            BinaryPrimitives.WriteUInt16BigEndian(tail, (ushort)type);
            BinaryPrimitives.WriteUInt16BigEndian(tail[2..], 1); // IN
            ms.Write(tail);
        }
        return ms.ToArray();
    }

    public static List<DnsRecord> Parse(byte[] msg)
    {
        var records = new List<DnsRecord>();
        if (msg.Length < 12)
        {
            return records;
        }
        int qd = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(4));
        int rr = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(6))
                 + BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(8))
                 + BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(10));
        int pos = 12;
        for (int i = 0; i < qd; i++)
        {
            ReadName(msg, ref pos);
            pos += 4;
        }
        for (int i = 0; i < rr && pos + 10 <= msg.Length; i++)
        {
            string name = ReadName(msg, ref pos);
            if (pos + 10 > msg.Length)
            {
                break;
            }
            var type = (DnsType)BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos));
            uint ttl = BinaryPrimitives.ReadUInt32BigEndian(msg.AsSpan(pos + 4));
            int len = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos + 8));
            pos += 10;
            int start = pos;
            if (start + len > msg.Length)
            {
                break;
            }
            pos = start + len;
            switch (type)
            {
                case DnsType.Ptr:
                {
                    int p = start;
                    records.Add(new DnsRecord { Name = name, Type = type, Ttl = ttl, Target = ReadName(msg, ref p) });
                    break;
                }
                case DnsType.Srv when len >= 7:
                {
                    int p = start + 6;
                    records.Add(new DnsRecord
                    {
                        Name = name, Type = type, Ttl = ttl,
                        Port = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(start + 4)),
                        Target = ReadName(msg, ref p),
                    });
                    break;
                }
                case DnsType.A when len == 4:
                    records.Add(new DnsRecord { Name = name, Type = type, Ttl = ttl, Address = new IPAddress(msg.AsSpan(start, 4)) });
                    break;
                case DnsType.Txt:
                {
                    var texts = new List<string>();
                    int p = start;
                    while (p < start + len)
                    {
                        int l = msg[p++];
                        if (p + l > start + len)
                        {
                            break;
                        }
                        texts.Add(Encoding.UTF8.GetString(msg, p, l));
                        p += l;
                    }
                    records.Add(new DnsRecord { Name = name, Type = type, Ttl = ttl, Texts = texts });
                    break;
                }
            }
        }
        return records;
    }

    private static string ReadName(byte[] msg, ref int pos)
    {
        var labels = new List<string>();
        int p = pos;
        bool jumped = false;
        int guard = 0;
        while (p < msg.Length && guard++ < 128)
        {
            int len = msg[p];
            if (len == 0)
            {
                p++;
                break;
            }
            if ((len & 0xc0) == 0xc0)
            {
                if (p + 1 >= msg.Length)
                {
                    break;
                }
                int target = ((len & 0x3f) << 8) | msg[p + 1];
                if (!jumped)
                {
                    pos = p + 2;
                }
                jumped = true;
                p = target;
                continue;
            }
            p++;
            if (p + len > msg.Length)
            {
                break;
            }
            labels.Add(Encoding.UTF8.GetString(msg, p, len));
            p += len;
        }
        if (!jumped)
        {
            pos = p;
        }
        return string.Join('.', labels);
    }
}
