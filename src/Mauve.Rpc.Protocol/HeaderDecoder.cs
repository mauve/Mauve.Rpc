using System.Buffers.Binary;
using System.Text;

namespace Mauve.Rpc.Protocol;

internal static class HeaderDecoder
{
    internal static ParseError Decode(
        ReadOnlySpan<byte> bytes,
        int size,
        MessageReaderLimits limits,
        out MessageHeader? header)
    {
        header = null;
        var input = new HeaderCursor(bytes);

        if (!input.TryRead(3, out ReadOnlySpan<byte> type))
        {
            return ParseError.InvalidHeader;
        }

        MessageType messageType;
        if (type.SequenceEqual("req"u8))
        {
            messageType = MessageType.Request;
        }
        else if (type.SequenceEqual("res"u8))
        {
            messageType = MessageType.Response;
        }
        else
        {
            return ParseError.InvalidMessageType;
        }

        if (!input.TryUInt32(out uint messageId) ||
            !input.TryUInt32(out uint sequenceId) ||
            !input.TryUInt16(out ushort status))
        {
            return ParseError.InvalidHeader;
        }

        ParseError error = input.ReadAscii(out string traceParent);
        if (error != ParseError.None)
        {
            return error;
        }

        error = input.ReadAscii(out string target);

        if (error != ParseError.None)
        {
            return error;
        }

        if (target.Length == 0)
        {
            return ParseError.InvalidTarget;
        }

        error = input.ReadAscii(out string authorization);
        if (error != ParseError.None)
        {
            return error;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var exactKeys = new HashSet<string>(StringComparer.Ordinal);

        if (!input.TryByte(out byte headerCount))
        {
            return ParseError.InvalidHeader;
        }

        for (int i = 0; i < headerCount; i++)
        {
            error = input.ReadAscii(out string key);
            if (error != ParseError.None)
            {
                return error;
            }

            if (key.Length == 0 || !key.All(IsTokenCharacter))
            {
                return ParseError.InvalidHeaderName;
            }

            if (!exactKeys.Add(key))
            {
                return ParseError.DuplicateHeaderName;
            }

            error = input.ReadAscii(out string value);
            if (error != ParseError.None)
            {
                return error;
            }

            headers[key] = value;
        }

        if (!input.TryByte(out byte count))
        {
            return ParseError.InvalidHeader;
        }

        if (count > limits.MaxPayloadCount)
        {
            return ParseError.TooManyPayloads;
        }

        var descriptors = new List<PayloadDescriptor>(count);
        var names = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < count; i++)
        {
            error = input.ReadAscii(out string name);
            if (error != ParseError.None)
            {
                return error;
            }

            error = input.ReadAscii(out string contentType);
            if (error != ParseError.None)
            {
                return error;
            }

            if (name.Length == 0 || !names.Add(name))
            {
                return ParseError.InvalidPayloadName;
            }

            if (i == 0 && (name != "arguments" || contentType != "cbor"))
            {
                return ParseError.InvalidArguments;
            }

            descriptors.Add(new PayloadDescriptor(name, contentType));
        }

        if (!input.IsComplete)
        {
            return ParseError.InvalidHeader;
        }

        header = new MessageHeader(
            size, messageType, messageId, sequenceId, status, traceParent, target, authorization, headers, descriptors);
        return ParseError.None;
    }

    internal static bool IsTokenCharacter(char character) =>
        character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
            or '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.'
            or '^' or '_' or '`' or '|' or '~';
}

internal ref struct HeaderCursor(ReadOnlySpan<byte> input)
{
    private readonly ReadOnlySpan<byte> bytes = input;
    private int position;

    internal readonly bool IsComplete => position == bytes.Length;

    internal bool TryRead(int length, out ReadOnlySpan<byte> result)
    {
        if (length > bytes.Length - position)
        {
            result = default;
            return false;
        }

        result = bytes.Slice(position, length);
        position += length;
        return true;
    }

    internal bool TryByte(out byte value)
    {
        if (!TryRead(1, out ReadOnlySpan<byte> result))
        {
            value = default;
            return false;
        }

        value = result[0];
        return true;
    }

    internal bool TryUInt16(out ushort value)
    {
        if (!TryRead(2, out ReadOnlySpan<byte> result))
        {
            value = default;
            return false;
        }

        value = BinaryPrimitives.ReadUInt16LittleEndian(result);
        return true;
    }

    internal bool TryUInt32(out uint value)
    {
        if (!TryRead(4, out ReadOnlySpan<byte> result))
        {
            value = default;
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(result);
        return true;
    }

    internal ParseError ReadAscii(out string value)
    {
        value = string.Empty;

        if (!TryUInt16(out ushort length) || !TryRead(length, out ReadOnlySpan<byte> result))
        {
            return ParseError.InvalidHeader;
        }

        foreach (byte item in result)
        {
            if (item > 0x7f)
            {
                return ParseError.InvalidAscii;
            }
        }

        value = Encoding.ASCII.GetString(result);
        return ParseError.None;
    }
}
