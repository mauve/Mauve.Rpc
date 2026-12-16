using System.Buffers.Binary;

namespace Mauve.Rpc.Protocol;

/// <summary>Incrementally parses one message and emits payload chunks without buffering payloads.</summary>
/// <remarks>
/// The caller must enforce the enclosing frame boundary. Receiver events are tentative until
/// completion and frame-boundary validation. Instances are single-use, not thread-safe, and not reentrant.
/// Receiver exceptions propagate; after one the parser must not be reused.
/// </remarks>
public sealed class MessageParser
{
    private readonly IMessageReceiver? receiver;
    private readonly HeaderParser? headerParser;
    private readonly MessageReaderLimits? limits;
    private readonly byte[] prefix = new byte[4];
    private MessageHeader? header;
    private int payloadIndex;
    private int prefixLength;
    private int payloadRemaining;
    private long payloadBytes;
    private long messageBytes;
    private byte payloadVersion;
    private PayloadState payloadState;
    private ParseStatus status;
    private ParseError error;

    /// <summary>Creates a single-use message parser.</summary>
    /// <param name="limits">Nonnegative resource limits.</param>
    /// <param name="receiver">The synchronous message receiver.</param>
    public MessageParser(MessageReaderLimits limits, IMessageReceiver receiver)
    {
        this.receiver = receiver;
        this.limits = limits;
        if (limits is null || !limits.IsValid || receiver is null)
        {
            status = ParseStatus.Error;
            error = ParseError.InvalidConfiguration;
        }
        else
        {
            headerParser = new HeaderParser(limits, new HeaderCapture(this));
        }
    }

    /// <summary>Consumes bytes for one message and synchronously emits borrowed payload chunks.</summary>
    /// <param name="chunk">Available input; bytes after this message are not consumed.</param>
    /// <returns>State and the number of bytes consumed from this chunk.</returns>
    public ParseResult Parse(ReadOnlyMemory<byte> chunk)
    {
        if (status != ParseStatus.NeedMoreData)
        {
            return new(status, 0, error);
        }

        int consumed = 0;
        if (header is null)
        {
            ParseResult result = headerParser!.Parse(chunk);
            consumed = result.BytesConsumed;
            messageBytes += consumed;
            if (result.Status == ParseStatus.Error)
            {
                return Fail(result.Error, consumed);
            }

            if (result.Status == ParseStatus.NeedMoreData)
            {
                return new(status, consumed, error);
            }
        }

        while (payloadIndex < header!.Payloads.Count)
        {
            if (payloadState == PayloadState.Version)
            {
                if (messageBytes == limits!.MaxMessageBytes)
                {
                    return Fail(ParseError.MessageTooLarge, consumed);
                }

                if (consumed == chunk.Length)
                {
                    return new(status, consumed, error);
                }

                payloadVersion = chunk.Span[consumed++];
                messageBytes++;
                if (payloadVersion is not (1 or 2))
                {
                    return Fail(ParseError.UnsupportedPayloadVersion, consumed);
                }

                payloadBytes = 0;
                receiver!.OnPayloadStart(header.Payloads[payloadIndex]);
                payloadState = PayloadState.Length;
            }

            if (payloadState == PayloadState.Length)
            {
                int width = payloadVersion == 1 ? 4 : 2;
                while (prefixLength < width && consumed < chunk.Length && messageBytes < limits!.MaxMessageBytes)
                {
                    prefix[prefixLength++] = chunk.Span[consumed++];
                    messageBytes++;
                }

                if (prefixLength < width)
                {
                    if (messageBytes == limits!.MaxMessageBytes)
                    {
                        return Fail(ParseError.MessageTooLarge, consumed);
                    }

                    return new(status, consumed, error);
                }

                uint length = width == 4
                    ? BinaryPrimitives.ReadUInt32LittleEndian(prefix)
                    : BinaryPrimitives.ReadUInt16LittleEndian(prefix);
                prefixLength = 0;
                if (length > limits!.MaxPayloadBytes - payloadBytes)
                {
                    return Fail(ParseError.PayloadTooLarge, consumed);
                }

                if (length > limits.MaxMessageBytes - messageBytes)
                {
                    return Fail(ParseError.MessageTooLarge, consumed);
                }

                if (length == 0)
                {
                    EndPayload();
                    continue;
                }

                payloadBytes += length;
                payloadRemaining = (int)length;
                payloadState = PayloadState.Content;
            }

            int count = Math.Min(payloadRemaining, chunk.Length - consumed);
            if (count == 0)
            {
                return new(status, consumed, error);
            }

            receiver!.OnPayloadChunk(chunk.Slice(consumed, count));
            consumed += count;
            messageBytes += count;
            payloadRemaining -= count;
            if (payloadRemaining == 0)
            {
                if (payloadVersion == 1)
                {
                    EndPayload();
                }
                else
                {
                    payloadState = PayloadState.Length;
                }
            }
        }

        status = ParseStatus.Completed;
        return new(status, consumed, error);
    }

    /// <summary>Signals end of input; an incomplete message becomes an <see cref="ParseError.UnexpectedEnd"/> error.</summary>
    /// <returns>The terminal state with zero bytes consumed.</returns>
    public ParseResult Finish() =>
        status == ParseStatus.NeedMoreData ? Fail(ParseError.UnexpectedEnd, 0) : new(status, 0, error);

    private void EndPayload()
    {
        receiver!.OnPayloadEnd();
        payloadIndex++;
        payloadState = PayloadState.Version;
    }

    private ParseResult Fail(ParseError failure, int consumed)
    {
        status = ParseStatus.Error;
        error = failure;
        return new(status, consumed, error);
    }

    private enum PayloadState { Version, Length, Content }

    private sealed class HeaderCapture(MessageParser parser) : IHeaderReceiver
    {
        public void OnHeader(MessageHeader parsedHeader)
        {
            parser.header = parsedHeader;
            parser.receiver!.OnHeader(parsedHeader);
        }
    }
}
