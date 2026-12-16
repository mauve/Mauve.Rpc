namespace Mauve.Rpc.Protocol;

/// <summary>Delivers one frame whose byte length is supplied by the caller.</summary>
/// <remarks>
/// This parser does not interpret frame contents. Create a new instance for each frame;
/// instances are not thread-safe or reentrant.
/// Receiver exceptions propagate; after one the parser must not be reused.
/// </remarks>
public sealed class FrameParser
{
    private readonly IFrameReceiver? receiver;
    private int remaining;
    private ParseStatus status;
    private ParseError error;

    /// <summary>Creates a frame parser with an explicit length and maximum size.</summary>
    /// <param name="frameLength">The length supplied by the framing transport.</param>
    /// <param name="maxFrameBytes">The maximum permitted frame size.</param>
    /// <param name="receiver">The synchronous frame chunk receiver.</param>
    public FrameParser(int frameLength, int maxFrameBytes, IFrameReceiver receiver)
    {
        this.receiver = receiver;
        if (frameLength < 0 || maxFrameBytes < 0 || receiver is null)
        {
            status = ParseStatus.Error;
            error = ParseError.InvalidConfiguration;
        }
        else if (frameLength > maxFrameBytes)
        {
            status = ParseStatus.Error;
            error = ParseError.FrameTooLarge;
        }
        else
        {
            remaining = frameLength;
            status = frameLength == 0 ? ParseStatus.Completed : ParseStatus.NeedMoreData;
        }
    }

    /// <summary>Consumes up to the remaining frame length and synchronously emits borrowed chunks.</summary>
    /// <param name="chunk">Available input; it may contain bytes after this frame.</param>
    /// <returns>State and the number of bytes consumed from this chunk.</returns>
    public ParseResult Parse(ReadOnlyMemory<byte> chunk)
    {
        if (status != ParseStatus.NeedMoreData)
        {
            return new(status, 0, error);
        }

        int consumed = Math.Min(remaining, chunk.Length);
        if (consumed > 0)
        {
            receiver!.OnFrameChunk(chunk[..consumed]);
        }

        remaining -= consumed;
        if (remaining == 0)
        {
            status = ParseStatus.Completed;
        }

        return new(status, consumed, error);
    }

    /// <summary>Signals end of input; an incomplete frame becomes an <see cref="ParseError.UnexpectedEnd"/> error.</summary>
    /// <returns>The terminal state with zero bytes consumed.</returns>
    public ParseResult Finish()
    {
        if (status == ParseStatus.NeedMoreData)
        {
            status = ParseStatus.Error;
            error = ParseError.UnexpectedEnd;
        }

        return new(status, 0, error);
    }
}
