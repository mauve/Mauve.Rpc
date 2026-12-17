using System.Buffers.Binary;
using System.Text;

namespace Mauve.Rpc.Protocol;

/// <summary>Metadata for a message to be written in version 1 format.</summary>
/// <param name="MessageType">The kind of message.</param>
/// <param name="FlowId">Unsigned 32-bit flow identifier associated with the message.</param>
/// <param name="MessageId">Unsigned 16-bit identifier for correlating messages within a flow.</param>
/// <param name="StatusCode">Unsigned status code.</param>
/// <param name="TraceParent">Exactly 26 uninterpreted trace bytes.</param>
/// <param name="Target">Nonempty ASCII target.</param>
/// <param name="Authorization">ASCII authorization value, possibly empty.</param>
/// <param name="Headers">Ordered custom header names and values.</param>
/// <param name="Payloads">Ordered payload descriptors without sizes.</param>
public sealed record MessageWriterHeader(
    MessageType MessageType, uint FlowId, ushort MessageId, ushort StatusCode,
    ReadOnlyMemory<byte> TraceParent, string Target, string Authorization,
    IReadOnlyList<KeyValuePair<string, string>> Headers, IReadOnlyList<PayloadDescriptor> Payloads);

/// <summary>Writes one version 1 message to a caller-owned stream.</summary>
/// <remarks>
/// Instances are single-use and not thread-safe. The stream remains open. Input memory must
/// remain unchanged until an asynchronous write completes. An unsuccessful write can leave
/// a partial frame; the caller must discard it. Completion does not flush the stream.
/// </remarks>
public sealed class MessageWriter
{
    private readonly Stream stream;
    private readonly MessageReaderLimits limits;
    private int payloadCount;
    private int payloadIndex;
    private long messageBytes;
    private long payloadBytes;
    private uint declaredSize;
    private WriterState state;

    /// <summary>Creates a writer with explicit nonnegative resource limits.</summary>
    public MessageWriter(Stream stream, MessageReaderLimits limits)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(limits);
        if (!stream.CanWrite)
        {
            throw new ArgumentException("The stream must be writable.", nameof(stream));
        }

        if (!limits.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(limits), "Limits must be nonnegative.");
        }

        this.stream = stream;
        this.limits = limits;
    }

    /// <summary>Validates and writes the complete header before any payloads.</summary>
    public async ValueTask WriteHeaderAsync(MessageWriterHeader header, CancellationToken cancellationToken = default)
    {
        Require(WriterState.Header);
        ArgumentNullException.ThrowIfNull(header);
        byte[] bytes = EncodeHeader(header, limits, out int count);
        await WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        messageBytes = bytes.Length;
        payloadCount = count;
        state = WriterState.BetweenPayloads;
    }

    /// <summary>Starts the next payload with a known content size.</summary>
    public async ValueTask BeginSizedPayloadAsync(uint size, CancellationToken cancellationToken = default)
    {
        RequireNextPayload();
        if (size > limits.MaxPayloadBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(size), "Payload exceeds the configured limit.");
        }

        EnsureWireSize(5L + size);
        byte[] prefix = new byte[5];
        prefix[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(1), size);
        await WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
        messageBytes += prefix.Length;
        declaredSize = size;
        payloadBytes = 0;
        state = WriterState.Sized;
    }

    /// <summary>Starts the next payload without a predeclared content size.</summary>
    public async ValueTask BeginChunkedPayloadAsync(CancellationToken cancellationToken = default)
    {
        RequireNextPayload();
        EnsureWireSize(3);
        await WriteAsync(new byte[] { 2 }, cancellationToken).ConfigureAwait(false);
        messageBytes++;
        payloadBytes = 0;
        state = WriterState.Chunked;
    }

    /// <summary>Writes payload content, splitting chunked writes into uint16-sized chunks.</summary>
    public async ValueTask WritePayloadAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        if (state is not (WriterState.Sized or WriterState.Chunked))
        {
            throw new InvalidOperationException("A payload must be started before writing content.");
        }

        if (content.Length > limits.MaxPayloadBytes - payloadBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(content), "Payload exceeds the configured limit.");
        }

        if (state == WriterState.Sized)
        {
            if (content.Length > declaredSize - payloadBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(content), "Content exceeds the declared payload size.");
            }

            EnsureWireSize(content.Length);
            if (content.IsEmpty)
            {
                return;
            }

            await WriteAsync(content, cancellationToken).ConfigureAwait(false);
            messageBytes += content.Length;
            payloadBytes += content.Length;
            return;
        }

        long chunkCount = (content.Length + (long)ushort.MaxValue - 1) / ushort.MaxValue;
        EnsureWireSize(content.Length + chunkCount * 2 + 2);
        while (!content.IsEmpty)
        {
            int count = Math.Min(content.Length, ushort.MaxValue);
            byte[] prefix = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(prefix, (ushort)count);
            await WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
            await WriteAsync(content[..count], cancellationToken).ConfigureAwait(false);
            messageBytes += count + 2;
            payloadBytes += count;
            content = content[count..];
        }
    }

    /// <summary>Ends the current payload, requiring its declared size or writing a chunk terminator.</summary>
    public async ValueTask EndPayloadAsync(CancellationToken cancellationToken = default)
    {
        if (state == WriterState.Sized)
        {
            if (payloadBytes != declaredSize)
            {
                throw new InvalidOperationException("Payload does not match its declared size.");
            }
        }
        else if (state == WriterState.Chunked)
        {
            EnsureWireSize(2);
            await WriteAsync(new byte[2], cancellationToken).ConfigureAwait(false);
            messageBytes += 2;
        }
        else
        {
            throw new InvalidOperationException("No payload is active.");
        }

        payloadIndex++;
        state = WriterState.BetweenPayloads;
    }

    /// <summary>Completes the message after every declared payload has ended.</summary>
    public void Complete()
    {
        Require(WriterState.BetweenPayloads);
        if (payloadIndex != payloadCount)
        {
            throw new InvalidOperationException("Not all payloads have been written.");
        }

        state = WriterState.Completed;
    }

    private static byte[] EncodeHeader(MessageWriterHeader header, MessageReaderLimits limits, out int payloadCount)
    {
        if (header.MessageType is not (
            MessageType.Request or MessageType.Response or MessageType.Notification or MessageType.Cancel or MessageType.CancelResponse))
        {
            throw new ArgumentOutOfRangeException(nameof(header), "Unsupported message type.");
        }

        string type = MessageTypeCodec.ToString(header.MessageType);

        if (header.TraceParent.Length != 26)
        {
            throw new ArgumentException("Trace context must contain 26 bytes.", nameof(header));
        }

        ArgumentNullException.ThrowIfNull(header.Headers);
        ArgumentNullException.ThrowIfNull(header.Payloads);
        if (header.Headers.Count > byte.MaxValue)
        {
            throw new ArgumentException("Too many custom headers.", nameof(header));
        }

        if (header.Payloads.Count > byte.MaxValue || header.Payloads.Count > limits.MaxPayloadCount)
        {
            throw new ArgumentException("Too many payloads.", nameof(header));
        }

        KeyValuePair<string, string>[] headers = header.Headers.ToArray();
        PayloadDescriptor[] payloads = header.Payloads.ToArray();
        if (headers.Length > byte.MaxValue)
        {
            throw new ArgumentException("Too many custom headers.", nameof(header));
        }

        if (payloads.Length > byte.MaxValue || payloads.Length > limits.MaxPayloadCount)
        {
            throw new ArgumentException("Too many payloads.", nameof(header));
        }

        long size = 4 + 3 + 4 + 2 + 2 + 26 + 1 + 1;
        size += StringSize(header.Target, "target");
        if (header.Target.Length == 0)
        {
            throw new ArgumentException("Target must not be empty.", nameof(header));
        }

        size += StringSize(header.Authorization, "authorization");
        var exactKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, value) in headers)
        {
            size += StringSize(key, "header name") + StringSize(value, "header value");
            if (key.Length == 0 || !key.All(HeaderDecoder.IsTokenCharacter) || !exactKeys.Add(key))
            {
                throw new ArgumentException("Invalid or duplicate header name.", nameof(header));
            }
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < payloads.Length; i++)
        {
            PayloadDescriptor payload = payloads[i] ?? throw new ArgumentException("Payload descriptor is null.", nameof(header));
            size += StringSize(payload.Name, "payload name") + StringSize(payload.ContentType, "content type");
            if (payload.Name.Length == 0 || !names.Add(payload.Name))
            {
                throw new ArgumentException("Invalid or duplicate payload name.", nameof(header));
            }

            if (i == 0 && (payload.Name != "arguments" || payload.ContentType != "cbor"))
            {
                throw new ArgumentException("The first payload must be arguments with content type cbor.", nameof(header));
            }
        }

        if (size > 0xffffff || size > limits.MaxHeaderBytes || size > limits.MaxMessageBytes)
        {
            throw new ArgumentException("Header exceeds the configured or wire size limit.", nameof(header));
        }

        byte[] bytes = new byte[(int)size];
        int position = 0;
        bytes[position++] = 1;
        bytes[position++] = (byte)size;
        bytes[position++] = (byte)(size >> 8);
        bytes[position++] = (byte)(size >> 16);
        Encoding.ASCII.GetBytes(type, bytes.AsSpan(position, 3));
        position += 3;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(position), header.FlowId);
        position += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(position), header.MessageId);
        position += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(position), header.StatusCode);
        position += 2;
        header.TraceParent.Span.CopyTo(bytes.AsSpan(position));
        position += 26;
        WriteString(bytes, ref position, header.Target);
        WriteString(bytes, ref position, header.Authorization);
        bytes[position++] = (byte)headers.Length;
        foreach (var (key, value) in headers)
        {
            WriteString(bytes, ref position, key);
            WriteString(bytes, ref position, value);
        }

        bytes[position++] = (byte)payloads.Length;
        foreach (PayloadDescriptor payload in payloads)
        {
            WriteString(bytes, ref position, payload.Name);
            WriteString(bytes, ref position, payload.ContentType);
        }

        payloadCount = payloads.Length;
        return bytes;
    }

    private static int StringSize(string value, string field)
    {
        if (value is null)
        {
            throw new ArgumentException($"The {field} is null.");
        }

        if (value.Length > ushort.MaxValue || value.Any(character => character > 0x7f))
        {
            throw new ArgumentException($"The {field} must be ASCII and fit a uint16 length.");
        }

        return value.Length + 2;
    }

    private static void WriteString(byte[] bytes, ref int position, string value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(position), (ushort)value.Length);
        position += 2;
        position += Encoding.ASCII.GetBytes(value, bytes.AsSpan(position));
    }

    private void RequireNextPayload()
    {
        Require(WriterState.BetweenPayloads);
        if (payloadIndex >= payloadCount)
        {
            throw new InvalidOperationException("No payload remains.");
        }
    }

    private void Require(WriterState expected)
    {
        if (state != expected)
        {
            throw new InvalidOperationException("The writer is not in the required state.");
        }
    }

    private void EnsureWireSize(long additionalBytes)
    {
        if (additionalBytes > limits.MaxMessageBytes - messageBytes)
        {
            throw new InvalidOperationException("Message exceeds the configured size limit.");
        }
    }

    private async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        bool succeeded = false;
        try
        {
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            succeeded = true;
        }
        finally
        {
            if (!succeeded)
            {
                state = WriterState.Failed;
            }
        }
    }

    private enum WriterState { Header, BetweenPayloads, Sized, Chunked, Completed, Failed }
}
