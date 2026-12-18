using System.Text;
using Mauve.Rpc.Protocol;

var limits = new MessageReaderLimits(
    MaxMessageBytes: 1_000_000, MaxHeaderBytes: 16_384, MaxPayloadCount: 16, MaxPayloadBytes: 500_000);

// Write one request message with a sized "arguments" payload and a chunked text payload.
using var frame = new MemoryStream();
var writer = new MessageWriter(frame, limits);
await writer.WriteHeaderAsync(new MessageWriterHeader(
    MessageType.Request, FlowId: 42, MessageId: 0, StatusCode: 0,
    TraceParent: "", Target: "/greet", Authorization: "",
    Headers: [new("x-example", "framing")],
    Payloads: [new PayloadDescriptor("arguments", "cbor"), new PayloadDescriptor("body", "text/plain")]));
await writer.BeginSizedPayloadAsync(1);
await writer.WritePayloadAsync(new byte[] { 0xa0 });
await writer.EndPayloadAsync();
await writer.BeginChunkedPayloadAsync();
await writer.WritePayloadAsync(Encoding.UTF8.GetBytes("Hello, "));
await writer.WritePayloadAsync(Encoding.UTF8.GetBytes("RPC"));
await writer.EndPayloadAsync();
writer.Complete();

Console.WriteLine($"Wrote a {frame.Length}-byte frame.");

// Read the same frame back. The message borrows the frame memory, so keep it alive while reading.
ReadOnlyMemory<byte> bytes = frame.ToArray();
Message message = new MessageReader(limits).Read(bytes);
Console.WriteLine($"{message.MessageType} flow {message.FlowId} to {message.Target}");
Console.WriteLine($"x-example: {message.Headers["x-example"]}");
foreach (Payload payload in message.Payloads)
{
    Console.WriteLine($"{payload.Name} ({payload.ContentType}): {payload.Content.Length} bytes");
}

Console.WriteLine($"body text: {Encoding.UTF8.GetString(message.Payloads[1].Content)}");

// Invalid input fails closed with FormatException.
try
{
    _ = new MessageReader(limits).Read(bytes[..^3]);
}
catch (FormatException)
{
    Console.WriteLine("A truncated frame was rejected.");
}
