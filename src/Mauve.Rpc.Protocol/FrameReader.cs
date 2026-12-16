namespace Mauve.Rpc.Protocol;

/// <summary>Reads a caller-delimited frame from contiguous memory.</summary>
public sealed class FrameReader
{
    private readonly int maxFrameBytes;

    /// <summary>Creates a frame reader with a nonnegative maximum frame size.</summary>
    /// <param name="maxFrameBytes">The maximum permitted frame size.</param>
    /// <exception cref="ArgumentOutOfRangeException">The limit is negative.</exception>
    public FrameReader(int maxFrameBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxFrameBytes);
        this.maxFrameBytes = maxFrameBytes;
    }

    /// <summary>Reads the requested number of bytes, leaving any subsequent bytes outside the result.</summary>
    /// <param name="input">The available data, which remains owned by the caller.</param>
    /// <param name="frameLength">The length supplied by the framing transport.</param>
    /// <returns>A slice borrowed from <paramref name="input"/>.</returns>
    /// <exception cref="FormatException">The length is invalid, exceeds the limit, or exceeds available input.</exception>
    public ReadOnlyMemory<byte> Read(ReadOnlyMemory<byte> input, int frameLength)
    {
        var parser = new FrameParser(frameLength, maxFrameBytes, new FrameCapture());
        ParseResult result = parser.Parse(input);
        if (result.Status == ParseStatus.NeedMoreData)
        {
            result = parser.Finish();
        }

        if (result.Status == ParseStatus.Error)
        {
            throw new FormatException($"Invalid frame: {result.Error}.");
        }

        return input[..result.BytesConsumed];
    }

    private sealed class FrameCapture : IFrameReceiver
    {
        public void OnFrameChunk(ReadOnlyMemory<byte> chunk) { }
    }
}
