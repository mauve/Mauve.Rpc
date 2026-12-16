namespace Mauve.Rpc.Protocol;

/// <summary>Incrementally parses and validates one message header.</summary>
/// <remarks>
/// The parser copies the header into a bounded temporary buffer; the emitted header owns its data.
/// Instances are single-use, not thread-safe, and not reentrant.
/// Receiver exceptions propagate; after one the parser must not be reused.
/// </remarks>
public sealed class HeaderParser
{
    private readonly MessageReaderLimits? limits;
    private readonly IHeaderReceiver? receiver;
    private readonly byte[] prefix = new byte[4];
    private byte[]? buffer;
    private int prefixLength;
    private int buffered;
    private ParseStatus status;
    private ParseError error;

    /// <summary>Creates a single-use header parser.</summary>
    /// <param name="limits">Nonnegative resource limits.</param>
    /// <param name="receiver">The synchronous header receiver.</param>
    public HeaderParser(MessageReaderLimits limits, IHeaderReceiver receiver)
    {
        this.limits = limits;
        this.receiver = receiver;
        if (limits is null || !limits.IsValid || receiver is null)
        {
            status = ParseStatus.Error;
            error = ParseError.InvalidConfiguration;
        }
    }

    /// <summary>Consumes header bytes and emits the header once it is complete and valid.</summary>
    /// <param name="chunk">Available input, possibly including bytes after the header.</param>
    /// <returns>State and the number of bytes consumed from this chunk.</returns>
    public ParseResult Parse(ReadOnlyMemory<byte> chunk)
    {
        if (status != ParseStatus.NeedMoreData)
        {
            return new(status, 0, error);
        }

        int consumed = 0;
        if (prefixLength == 0 && !chunk.IsEmpty)
        {
            prefix[0] = chunk.Span[0];
            prefixLength = 1;
            consumed = 1;
            if (prefix[0] != 1)
            {
                return Fail(ParseError.UnsupportedVersion, consumed);
            }
        }

        if (prefixLength < prefix.Length)
        {
            int count = Math.Min(prefix.Length - prefixLength, chunk.Length - consumed);
            chunk.Span.Slice(consumed, count).CopyTo(prefix.AsSpan(prefixLength));
            prefixLength += count;
            consumed += count;
            if (prefixLength < prefix.Length)
            {
                return new(status, consumed, error);
            }
        }

        if (buffer is null)
        {
            int size = prefix[1] | (prefix[2] << 8) | (prefix[3] << 16);
            if (size < prefix.Length)
            {
                return Fail(ParseError.InvalidHeaderSize, consumed);
            }

            if (size > limits!.MaxHeaderBytes)
            {
                return Fail(ParseError.HeaderTooLarge, consumed);
            }

            if (size > limits.MaxMessageBytes)
            {
                return Fail(ParseError.MessageTooLarge, consumed);
            }

            buffer = new byte[size];
            prefix.CopyTo(buffer, 0);
            buffered = prefix.Length;
        }

        int copy = Math.Min(buffer.Length - buffered, chunk.Length - consumed);
        chunk.Span.Slice(consumed, copy).CopyTo(buffer.AsSpan(buffered));
        buffered += copy;
        consumed += copy;
        if (buffered < buffer.Length)
        {
            return new(status, consumed, error);
        }

        error = HeaderDecoder.Decode(buffer.AsSpan(4), buffer.Length, limits!, out MessageHeader? header);
        buffer = null;
        if (error != ParseError.None)
        {
            return Fail(error, consumed);
        }

        status = ParseStatus.Completed;
        receiver!.OnHeader(header!);
        return new(status, consumed, error);
    }

    /// <summary>Signals end of input; an incomplete header becomes an <see cref="ParseError.UnexpectedEnd"/> error.</summary>
    /// <returns>The terminal state with zero bytes consumed.</returns>
    public ParseResult Finish() =>
        status == ParseStatus.NeedMoreData ? Fail(ParseError.UnexpectedEnd, 0) : new(status, 0, error);

    private ParseResult Fail(ParseError failure, int consumed)
    {
        buffer = null;
        status = ParseStatus.Error;
        error = failure;
        return new(status, consumed, error);
    }
}
