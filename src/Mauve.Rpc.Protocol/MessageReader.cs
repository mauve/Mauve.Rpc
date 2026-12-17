using System.Buffers;

namespace Mauve.Rpc.Protocol;

/// <summary>Reads one complete version 1 message frame with explicit resource limits.</summary>
public sealed class MessageReader
{
    private readonly MessageReaderLimits limits;

    /// <summary>Creates a reader with nonnegative resource limits.</summary>
    /// <param name="limits">Maximum permitted frame, header, payload count and payload sizes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="limits"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A limit is negative.</exception>
    public MessageReader(MessageReaderLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (!limits.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(limits), "Limits must be nonnegative.");
        }

        this.limits = limits;
    }

    /// <summary>Reads exactly one complete frame without decoding payload contents.</summary>
    /// <param name="frame">The frame whose memory is borrowed by the returned message.</param>
    /// <returns>The complete message; the caller must keep the frame alive and unchanged.</returns>
    /// <exception cref="FormatException">The frame is malformed, unsupported, or exceeds a limit.</exception>
    public Message Read(ReadOnlyMemory<byte> frame)
    {
        if (frame.Length > limits.MaxMessageBytes)
        {
            throw new FormatException("Message exceeds the configured size limit.");
        }

        var receiver = new MessageCapture();
        var parser = new MessageParser(limits, receiver);
        ParseResult result = parser.Parse(frame);
        if (result.Status == ParseStatus.NeedMoreData)
        {
            result = parser.Finish();
        }

        if (result.Status == ParseStatus.Error)
        {
            throw new FormatException($"Invalid message: {result.Error}.");
        }

        if (result.BytesConsumed != frame.Length)
        {
            throw new FormatException("Trailing bytes after message.");
        }

        MessageHeader header = receiver.Header!;
        return new Message(header, frame.Slice(15, 26), receiver.Payloads);
    }

    private sealed class MessageCapture : IMessageReceiver
    {
        internal MessageHeader? Header { get; private set; }
        internal List<Payload> Payloads { get; } = [];
        private PayloadDescriptor? descriptor;
        private ReadOnlyMemory<byte> first;
        private PayloadSegment? start;
        private PayloadSegment? end;

        public void OnHeader(MessageHeader header) => Header = header;
        public void OnPayloadStart(PayloadDescriptor payload)
        {
            descriptor = payload;
            first = default;
            start = null;
            end = null;
        }

        public void OnPayloadChunk(ReadOnlyMemory<byte> chunk)
        {
            if (first.IsEmpty)
            {
                first = chunk;
                return;
            }

            start ??= end = new PayloadSegment(first);

            end = end!.Append(chunk);
        }

        public void OnPayloadEnd()
        {
            ReadOnlySequence<byte> content = start is null
                ? new ReadOnlySequence<byte>(first)
                : new ReadOnlySequence<byte>(start, 0, end!, end!.Memory.Length);
            Payloads.Add(new Payload(descriptor!.Name, descriptor.ContentType, content));
        }
    }

    private sealed class PayloadSegment : ReadOnlySequenceSegment<byte>
    {
        internal PayloadSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        internal PayloadSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new PayloadSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
