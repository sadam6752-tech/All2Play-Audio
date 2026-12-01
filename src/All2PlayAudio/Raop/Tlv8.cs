namespace All2PlayAudio.Raop;

/// <summary>TLV8 of the HomeKit pairing: values longer than 255 bytes are split into items of the same type.</summary>
public static class Tlv8
{
    public const byte Method = 0;
    public const byte Identifier = 1;
    public const byte Salt = 2;
    public const byte PublicKey = 3;
    public const byte Proof = 4;
    public const byte EncryptedData = 5;
    public const byte State = 6;
    public const byte Error = 7;
    public const byte Flags = 19;

    public static byte[] Encode(params (byte Type, byte[] Value)[] items)
    {
        var ms = new MemoryStream();
        foreach (var (type, value) in items)
        {
            int pos = 0;
            do
            {
                int n = Math.Min(255, value.Length - pos);
                ms.WriteByte(type);
                ms.WriteByte((byte)n);
                ms.Write(value, pos, n);
                pos += n;
            }
            while (pos < value.Length);
        }
        return ms.ToArray();
    }

    public static Dictionary<byte, byte[]> Decode(byte[] data)
    {
        var result = new Dictionary<byte, byte[]>();
        int pos = 0;
        byte? last = null;
        while (pos + 2 <= data.Length)
        {
            byte type = data[pos];
            int len = data[pos + 1];
            pos += 2;
            if (pos + len > data.Length)
            {
                break;
            }
            var value = data.AsSpan(pos, len).ToArray();
            pos += len;
            result[type] = last == type && result.TryGetValue(type, out var prev) ? [.. prev, .. value] : value;
            last = type;
        }
        return result;
    }
}
