using System.Buffers;
using Mauve.Rpc.Protocol;

namespace Mauve.Rpc;

internal static class MessageCodec
{
    internal static async Task<ReadOnlyMemory<byte>> EncodeAsync(MessageWriterHeader header,
        IReadOnlyList<Payload> payloads, MessageReaderLimits limits, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var writer = new MessageWriter(buffer, limits);
        await writer.WriteHeaderAsync(header, cancellationToken).ConfigureAwait(false);
        foreach (Payload payload in payloads)
        {
            if (payload.Content.Length > limits.MaxPayloadBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(payloads), "Payload exceeds the configured limit.");
            }

            await writer.BeginSizedPayloadAsync((uint)payload.Content.Length, cancellationToken).ConfigureAwait(false);
            foreach (ReadOnlyMemory<byte> segment in payload.Content)
            {
                await writer.WritePayloadAsync(segment, cancellationToken).ConfigureAwait(false);
            }

            await writer.EndPayloadAsync(cancellationToken).ConfigureAwait(false);
        }

        writer.Complete();
        return buffer.GetBuffer().AsMemory(0, checked((int)buffer.Length));
    }

    internal static Payload Arguments(ReadOnlyMemory<byte> bytes) => new("arguments", "cbor", new ReadOnlySequence<byte>(bytes));

    internal static PayloadDescriptor[] Descriptors(IReadOnlyList<Payload> payloads) =>
        payloads.Select(payload => new PayloadDescriptor(payload.Name, payload.ContentType)).ToArray();
}
