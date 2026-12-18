using System.ComponentModel;
using System.Formats.Cbor;
using System.Text;

namespace Mauve.Rpc.Bindings;

/// <summary>Budgeted CBOR writer used by generated codecs.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RpcCborWriter(int maxBytes)
{
    private readonly CborWriter writer = new(CborConformanceMode.Strict);
    private int depth;
    private static int IntegerSize(ulong value) => value switch
    {
        < 24 => 1,
        <= byte.MaxValue => 2,
        <= ushort.MaxValue => 3,
        <= uint.MaxValue => 5,
        _ => 9
    };

    private void Reserve(long bytes)
    {
        if (bytes < 0 || writer.BytesWritten + bytes > maxBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "Typed CBOR exceeds the payload budget.");
        }
    }

    private void Begin(int count)
    {
        if (count < 0 || count > Math.Min(maxBytes, 65_536) || depth >= 64)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Typed CBOR exceeds collection or nesting limits.");
        }

        Reserve(IntegerSize((ulong)count));
        depth++;
    }

    public void WriteStartArray(int count) { Begin(count); writer.WriteStartArray(count); }
    public void WriteEndArray() { writer.WriteEndArray(); depth--; }
    public void WriteStartMap(int count) { Begin(count); writer.WriteStartMap(count); }
    public void WriteEndMap() { writer.WriteEndMap(); depth--; }
    public void WriteNull() { Reserve(1); writer.WriteNull(); }
    public void WriteBoolean(bool value) { Reserve(1); writer.WriteBoolean(value); }
    public void WriteInt32(int value) { Reserve(IntegerSize(value >= 0 ? (ulong)value : (ulong)(-1L - value))); writer.WriteInt32(value); }
    public void WriteInt64(long value) { Reserve(IntegerSize(value >= 0 ? (ulong)value : (ulong)(-1 - value))); writer.WriteInt64(value); }
    public void WriteUInt32(uint value) { Reserve(IntegerSize(value)); writer.WriteUInt32(value); }
    public void WriteUInt64(ulong value) { Reserve(IntegerSize(value)); writer.WriteUInt64(value); }
    public void WriteSingle(float value) { Reserve(5); writer.WriteSingle(value); }
    public void WriteDouble(double value) { Reserve(9); writer.WriteDouble(value); }
    public void WriteTextString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        int length = Encoding.UTF8.GetByteCount(value);
        Reserve((long)length + IntegerSize((ulong)length));
        writer.WriteTextString(value);
    }

    public void WriteByteString(byte[] value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Reserve((long)value.Length + IntegerSize((ulong)value.Length));
        writer.WriteByteString(value);
    }

    internal byte[] Encode()
    {
        if (depth != 0)
        {
            throw new InvalidOperationException("The generated CBOR value is incomplete.");
        }

        return writer.Encode();
    }
}

/// <summary>Strict, bounded reader used by generated codecs.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RpcCborReader
{
    private readonly CborReader reader;
    private readonly int maxCount;
    private int depth;

    public RpcCborReader(ReadOnlyMemory<byte> bytes)
    {
        reader = new CborReader(bytes, CborConformanceMode.Strict);
        maxCount = Math.Min(bytes.Length, 65_536);
    }

    private int Begin(int? count)
    {
        if (count is null || count < 0 || count > maxCount || depth >= 64)
        {
            throw new FormatException("Typed CBOR exceeds collection or nesting limits, or uses indefinite lengths.");
        }

        depth++;
        return count.Value;
    }

    public int ReadStartArray() => Begin(reader.ReadStartArray());
    public void ReadEndArray() { reader.ReadEndArray(); depth--; }
    public int ReadStartMap() => Begin(reader.ReadStartMap());
    public void ReadEndMap() { reader.ReadEndMap(); depth--; }
    public bool TryReadNull()
    {
        if (reader.PeekState() != CborReaderState.Null)
        {
            return false;
        }

        reader.ReadNull();
        return true;
    }

    public void ReadNull() => reader.ReadNull();
    public bool ReadBoolean() => reader.ReadBoolean();
    public int ReadInt32() => reader.ReadInt32();
    public long ReadInt64() => reader.ReadInt64();
    public uint ReadUInt32() => reader.ReadUInt32();
    public ulong ReadUInt64() => reader.ReadUInt64();
    public float ReadSingle() => reader.ReadSingle();
    public double ReadDouble() => reader.ReadDouble();
    public string ReadTextString() => reader.ReadTextString();
    public byte[] ReadByteString() => reader.ReadByteString();
    public void Complete()
    {
        if (depth != 0 || reader.BytesRemaining != 0)
        {
            throw new FormatException("Typed CBOR has trailing data or an incomplete container.");
        }
    }
}
