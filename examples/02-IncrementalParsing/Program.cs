using Mauve.Rpc.Protocol;

var limits = new MessageReaderLimits(
    MaxMessageBytes: 1_000_000, MaxHeaderBytes: 16_384, MaxPayloadCount: 16, MaxPayloadBytes: 500_000);

using var frame = new MemoryStream();
var writer = new MessageWriter(frame, limits);
await writer.WriteHeaderAsync(new MessageWriterHeader(
    MessageType.Request, FlowId: 7, MessageId: 0, StatusCode: 0,
    TraceParent: "", Target: "/stream", Authorization: "", Headers: [],
    Payloads: [new PayloadDescriptor("arguments", "cbor"), new PayloadDescriptor("body", "application/octet-stream")]));
await writer.BeginSizedPayloadAsync(1);
await writer.WritePayloadAsync(new byte[] { 0xa0 });
await writer.EndPayloadAsync();
await writer.BeginSizedPayloadAsync(10);
await writer.WritePayloadAsync(new byte[10]);
await writer.EndPayloadAsync();
writer.Complete();

var receiver = new PrintingReceiver();
var parser = new MessageParser(limits, receiver);
byte[] bytes = frame.ToArray();

// Feed arbitrary three-byte chunks, as a socket might deliver them.
const int chunkSize = 3;
ParseResult result = default;
for (int offset = 0; offset < bytes.Length && result.Status != ParseStatus.Completed; offset += chunkSize)
{
    ReadOnlyMemory<byte> chunk = bytes.AsMemory(offset, Math.Min(chunkSize, bytes.Length - offset));
    result = parser.Parse(chunk);
    if (result.Status == ParseStatus.Error)
    {
        throw new InvalidOperationException($"Parsing failed with {result.Error}.");
    }
}

Console.WriteLine($"Status: {result.Status}; payload bytes seen: {receiver.PayloadBytes}.");

internal sealed class PrintingReceiver : IMessageReceiver
{
    public long PayloadBytes { get; private set; }

    public void OnHeader(MessageHeader header) =>
        Console.WriteLine($"Header: {header.MessageType} flow {header.FlowId} to {header.Target}");

    public void OnPayloadStart(PayloadDescriptor payload) =>
        Console.WriteLine($"Payload start: {payload.Name} ({payload.ContentType})");

    // The chunk is borrowed for this call only; copy it to keep it.
    public void OnPayloadChunk(ReadOnlyMemory<byte> chunk) => PayloadBytes += chunk.Length;

    public void OnPayloadEnd() => Console.WriteLine("Payload end");
}
