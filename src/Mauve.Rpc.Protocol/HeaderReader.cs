namespace Mauve.Rpc.Protocol;

/// <summary>Reads exactly one complete message header from contiguous memory.</summary>
public sealed class HeaderReader
{
    private readonly MessageReaderLimits limits;

    /// <summary>Creates a reader with nonnegative resource limits.</summary>
    /// <param name="limits">Maximum permitted message, header, payload count and payload sizes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="limits"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A limit is negative.</exception>
    public HeaderReader(MessageReaderLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (!limits.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(limits), "Limits must be nonnegative.");
        }

        this.limits = limits;
    }

    /// <summary>Reads and validates one complete header.</summary>
    /// <param name="bytes">Exactly the encoded header bytes.</param>
    /// <returns>The owned parsed header.</returns>
    /// <exception cref="FormatException">The header is invalid, incomplete, or followed by extra bytes.</exception>
    public MessageHeader Read(ReadOnlyMemory<byte> bytes)
    {
        var receiver = new HeaderCapture();
        var parser = new HeaderParser(limits, receiver);
        ParseResult result = parser.Parse(bytes);
        if (result.Status == ParseStatus.NeedMoreData)
        {
            result = parser.Finish();
        }

        if (result.Status == ParseStatus.Error)
        {
            throw new FormatException($"Invalid header: {result.Error}.");
        }

        if (result.BytesConsumed != bytes.Length)
        {
            throw new FormatException("Trailing bytes after header.");
        }

        return receiver.Header!;
    }

    private sealed class HeaderCapture : IHeaderReceiver
    {
        internal MessageHeader? Header { get; private set; }

        public void OnHeader(MessageHeader header) => Header = header;
    }
}
