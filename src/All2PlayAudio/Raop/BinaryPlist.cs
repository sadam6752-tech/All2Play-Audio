using System.Buffers.Binary;
using System.Text;

namespace All2PlayAudio.Raop;

/// <summary>
/// Binary property lists (bplist00), the body format of AirPlay 2 SETUP. Values: Dictionary&lt;string, object?&gt;,
/// List&lt;object?&gt; (or arrays), string, long/int/ulong, bool, double, byte[].
/// </summary>
public static class BinaryPlist
{
    public static byte[] Write(object root)
    {
        var objects = new List<object>();
        var refs = new List<int[]>();
        Flatten(root, objects, refs);
        int refSize = objects.Count < 256 ? 1 : 2;
        var ms = new MemoryStream();
        ms.Write("bplist00"u8);
        var offsets = new long[objects.Count];
        for (int i = 0; i < objects.Count; i++)
        {
            offsets[i] = ms.Position;
            WriteObject(ms, objects[i], refs[i], refSize);
        }
        long tableOffset = ms.Position;
        int offsetSize = tableOffset < 256 ? 1 : tableOffset < 65536 ? 2 : 4;
        foreach (var o in offsets)
        {
            WriteSized(ms, (ulong)o, offsetSize);
        }
        Span<byte> trailer = stackalloc byte[32];
        trailer.Clear();
        trailer[6] = (byte)offsetSize;
        trailer[7] = (byte)refSize;
        BinaryPrimitives.WriteUInt64BigEndian(trailer[8..], (ulong)objects.Count);
        BinaryPrimitives.WriteUInt64BigEndian(trailer[16..], 0);
        BinaryPrimitives.WriteUInt64BigEndian(trailer[24..], (ulong)tableOffset);
        ms.Write(trailer);
        return ms.ToArray();
    }

    private static int Flatten(object value, List<object> objects, List<int[]> refs)
    {
        int index = objects.Count;
        objects.Add(value);
        refs.Add([]);
        switch (value)
        {
            case IDictionary<string, object?> dict:
            {
                var keys = dict.Keys.ToList();
                var r = new int[keys.Count * 2];
                for (int i = 0; i < keys.Count; i++)
                {
                    r[i] = Flatten(keys[i], objects, refs);
                }
                for (int i = 0; i < keys.Count; i++)
                {
                    r[keys.Count + i] = Flatten(dict[keys[i]] ?? "", objects, refs);
                }
                refs[index] = r;
                break;
            }
            case System.Collections.IList list when value is not byte[]:
            {
                var r = new int[list.Count];
                for (int i = 0; i < list.Count; i++)
                {
                    r[i] = Flatten(list[i] ?? "", objects, refs);
                }
                refs[index] = r;
                break;
            }
        }
        return index;
    }

    private static void WriteObject(Stream s, object value, int[] refs, int refSize)
    {
        switch (value)
        {
            case bool b:
                s.WriteByte(b ? (byte)0x09 : (byte)0x08);
                break;
            case int or long or uint or ulong or short or byte:
            {
                ulong v = Convert.ToUInt64(value is long l && l < 0 ? unchecked((ulong)l) : value);
                if (v <= 0xff) { s.WriteByte(0x10); WriteSized(s, v, 1); }
                else if (v <= 0xffff) { s.WriteByte(0x11); WriteSized(s, v, 2); }
                else if (v <= 0xffffffff) { s.WriteByte(0x12); WriteSized(s, v, 4); }
                else { s.WriteByte(0x13); WriteSized(s, v, 8); }
                break;
            }
            case double d:
                s.WriteByte(0x23);
                WriteSized(s, (ulong)BitConverter.DoubleToInt64Bits(d), 8);
                break;
            case byte[] data:
                WriteMarker(s, 0x40, data.Length);
                s.Write(data);
                break;
            case string str when str.All(c => c < 128):
                WriteMarker(s, 0x50, str.Length);
                s.Write(Encoding.ASCII.GetBytes(str));
                break;
            case string str:
                WriteMarker(s, 0x60, str.Length);
                s.Write(Encoding.BigEndianUnicode.GetBytes(str));
                break;
            case IDictionary<string, object?>:
                WriteMarker(s, 0xd0, refs.Length / 2);
                foreach (var r in refs) WriteSized(s, (ulong)r, refSize);
                break;
            case System.Collections.IList:
                WriteMarker(s, 0xa0, refs.Length);
                foreach (var r in refs) WriteSized(s, (ulong)r, refSize);
                break;
            default:
                throw new NotSupportedException($"plist: {value.GetType()}");
        }
    }

    private static void WriteMarker(Stream s, byte type, int count)
    {
        if (count < 15)
        {
            s.WriteByte((byte)(type | count));
            return;
        }
        s.WriteByte((byte)(type | 0x0f));
        if (count <= 0xff) { s.WriteByte(0x10); WriteSized(s, (ulong)count, 1); }
        else if (count <= 0xffff) { s.WriteByte(0x11); WriteSized(s, (ulong)count, 2); }
        else { s.WriteByte(0x12); WriteSized(s, (ulong)count, 4); }
    }

    private static void WriteSized(Stream s, ulong v, int size)
    {
        for (int i = size - 1; i >= 0; i--)
        {
            s.WriteByte((byte)(v >> (8 * i)));
        }
    }

    public static object? Read(byte[] data)
    {
        if (data.Length < 40 || Encoding.ASCII.GetString(data, 0, 6) != "bplist")
        {
            return null;
        }
        var t = data.AsSpan(data.Length - 32);
        int offsetSize = t[6];
        int refSize = t[7];
        int count = (int)BinaryPrimitives.ReadUInt64BigEndian(t[8..]);
        int top = (int)BinaryPrimitives.ReadUInt64BigEndian(t[16..]);
        int table = (int)BinaryPrimitives.ReadUInt64BigEndian(t[24..]);
        var offsets = new int[count];
        for (int i = 0; i < count; i++)
        {
            offsets[i] = (int)ReadSized(data, table + i * offsetSize, offsetSize);
        }
        return ReadObject(data, offsets, refSize, top, 0);
    }

    private static object? ReadObject(byte[] d, int[] offsets, int refSize, int index, int depth)
    {
        if (depth > 32 || index >= offsets.Length)
        {
            return null;
        }
        int p = offsets[index];
        byte marker = d[p];
        int type = marker >> 4;
        int info = marker & 0x0f;
        int ReadCount(ref int pos)
        {
            if (info != 0x0f)
            {
                return info;
            }
            int size = 1 << (d[pos] & 0x0f);
            int c = (int)ReadSized(d, pos + 1, size);
            pos += 1 + size;
            return c;
        }
        int q = p + 1;
        switch (type)
        {
            case 0x0:
                return info == 0x09 ? true : info == 0x08 ? false : null;
            case 0x1:
            {
                int size = 1 << info;
                ulong v = ReadSized(d, q, Math.Min(size, 8));
                return size == 8 ? unchecked((long)v) : (long)v;
            }
            case 0x2:
                return info == 3 ? BitConverter.Int64BitsToDouble((long)ReadSized(d, q, 8))
                    : BitConverter.Int32BitsToSingle((int)ReadSized(d, q, 4));
            case 0x3:
                return BitConverter.Int64BitsToDouble((long)ReadSized(d, q, 8));
            case 0x4:
            {
                int c = ReadCount(ref q);
                return d.AsSpan(q, c).ToArray();
            }
            case 0x5:
            {
                int c = ReadCount(ref q);
                return Encoding.ASCII.GetString(d, q, c);
            }
            case 0x6:
            {
                int c = ReadCount(ref q);
                return Encoding.BigEndianUnicode.GetString(d, q, c * 2);
            }
            case 0x8:
                return (long)ReadSized(d, q, info + 1);
            case 0xa:
            {
                int c = ReadCount(ref q);
                var list = new List<object?>();
                for (int i = 0; i < c; i++)
                {
                    list.Add(ReadObject(d, offsets, refSize, (int)ReadSized(d, q + i * refSize, refSize), depth + 1));
                }
                return list;
            }
            case 0xd:
            {
                int c = ReadCount(ref q);
                var dict = new Dictionary<string, object?>();
                for (int i = 0; i < c; i++)
                {
                    var key = ReadObject(d, offsets, refSize, (int)ReadSized(d, q + i * refSize, refSize), depth + 1)?.ToString() ?? "";
                    dict[key] = ReadObject(d, offsets, refSize, (int)ReadSized(d, q + (c + i) * refSize, refSize), depth + 1);
                }
                return dict;
            }
            default:
                return null;
        }
    }

    private static ulong ReadSized(byte[] d, int pos, int size)
    {
        ulong v = 0;
        for (int i = 0; i < size; i++)
        {
            v = (v << 8) | d[pos + i];
        }
        return v;
    }

    /// <summary>Text form for the log.</summary>
    public static string Describe(object? o, int depth = 0) => o switch
    {
        null => "null",
        Dictionary<string, object?> dict => "{" + string.Join(", ", dict.Select(kv => $"{kv.Key}: {Describe(kv.Value, depth + 1)}")) + "}",
        List<object?> list => "[" + string.Join(", ", list.Select(v => Describe(v, depth + 1))) + "]",
        byte[] b => b.Length <= 32 ? Convert.ToHexString(b) : $"<{b.Length} bytes>",
        _ => o.ToString() ?? "",
    };
}
