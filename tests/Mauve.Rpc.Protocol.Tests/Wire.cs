using System.Buffers.Binary;
using System.Text;

namespace Mauve.Rpc.Protocol.Tests;

internal static class Wire
{
    internal static readonly MessageReader Reader = new(new(16_384, 8_192, 16, 8_192));

    internal static byte[] Frame(
        (string Name, string ContentType, byte[] Content)[]? payloads = null,
        string type = "req", ushort status = 0, byte[]? trace = null,
        uint messageId = 0, uint sequenceId = 0,
        string target = "x", string authorization = "",
        (string Key, string Value)[]? headers = null, bool chunked = false)
    {
        payloads ??= [];
        headers ??= [];
        var result = new List<byte> { 1, 0, 0, 0 };
        result.AddRange(Encoding.ASCII.GetBytes(type));
        AddUInt32(result, messageId);
        AddUInt32(result, sequenceId);
        AddUInt16(result, status);
        result.AddRange(trace ?? new byte[26]);
        AddString(result, target);
        AddString(result, authorization);
        result.Add(checked((byte)headers.Length));
        foreach (var (key, value) in headers)
        {
            AddString(result, key);
            AddString(result, value);
        }

        result.Add(checked((byte)payloads.Length));
        foreach (var (name, contentType, _) in payloads)
        {
            AddString(result, name);
            AddString(result, contentType);
        }

        int size = result.Count;
        result[1] = (byte)size;
        result[2] = (byte)(size >> 8);
        result[3] = (byte)(size >> 16);
        foreach (var (_, _, content) in payloads)
        {
            if (chunked)
            {
                result.Add(2);
                for (int offset = 0; offset < content.Length;)
                {
                    int count = Math.Min(ushort.MaxValue, content.Length - offset);
                    AddUInt16(result, (ushort)count);
                    result.AddRange(content.AsSpan(offset, count).ToArray());
                    offset += count;
                }

                AddUInt16(result, 0);
            }
            else
            {
                result.Add(1);
                AddUInt32(result, (uint)content.Length);
                result.AddRange(content);
            }
        }

        return [.. result];
    }

    private static void AddString(List<byte> result, string value)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        AddUInt16(result, checked((ushort)bytes.Length));
        result.AddRange(bytes);
    }

    private static void AddUInt16(List<byte> result, ushort value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        result.AddRange(bytes.ToArray());
    }

    private static void AddUInt32(List<byte> result, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        result.AddRange(bytes.ToArray());
    }
}
