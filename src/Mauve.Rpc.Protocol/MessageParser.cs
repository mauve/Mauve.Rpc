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
    private MessageHeader? header;
    private int payloadIndex;
    private int payloadRemaining;
    private bool payloadStarted;
    private ParseStatus status;
    private ParseError error;

    /// <summary>Creates a single-use message parser.</summary>
    /// <param name="limits">Nonnegative resource limits.</param>
    /// <param name="receiver">The synchronous message receiver.</param>
    public MessageParser(MessageReaderLimits limits, IMessageReceiver receiver)
    {
        this.receiver = receiver;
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
        if (status != ParseStatus.NeedMoreData) return new(status, 0, error);
        int consumed = 0;
        if (header is null)
        {
            ParseResult result = headerParser!.Parse(chunk);
            consumed = result.BytesConsumed;
            if (result.Status == ParseStatus.Error) return Fail(result.Error, consumed);
            if (result.Status == ParseStatus.NeedMoreData) return new(status, consumed, error);
        }

        while (payloadIndex < header!.Payloads.Count)
        {
            if (!payloadStarted)
            {
                PayloadDescriptor descriptor = header.Payloads[payloadIndex];
                payloadRemaining = descriptor.Size;
                payloadStarted = true;
                receiver!.OnPayloadStart(descriptor);
            }

            if (payloadRemaining > 0)
            {
                int count = Math.Min(payloadRemaining, chunk.Length - consumed);
                if (count == 0) return new(status, consumed, error);
                receiver!.OnPayloadChunk(chunk.Slice(consumed, count));
                consumed += count;
                payloadRemaining -= count;
            }

            if (payloadRemaining == 0)
            {
                receiver!.OnPayloadEnd();
                payloadStarted = false;
                payloadIndex++;
            }
        }

        status = ParseStatus.Completed;
        return new(status, consumed, error);
    }

    /// <summary>Signals end of input; an incomplete message becomes an <see cref="ParseError.UnexpectedEnd"/> error.</summary>
    /// <returns>The terminal state with zero bytes consumed.</returns>
    public ParseResult Finish() =>
        status == ParseStatus.NeedMoreData ? Fail(ParseError.UnexpectedEnd, 0) : new(status, 0, error);

    private ParseResult Fail(ParseError failure, int consumed)
    {
        status = ParseStatus.Error;
        error = failure;
        return new(status, consumed, error);
    }

    private sealed class HeaderCapture(MessageParser parser) : IHeaderReceiver
    {
        public void OnHeader(MessageHeader parsedHeader)
        {
            parser.header = parsedHeader;
            parser.receiver!.OnHeader(parsedHeader);
        }
    }
}
