# Protocol and parsing internals

These low-level APIs underpin the session runtime. Most applications should use
[typed bindings and sessions](../guides/runtime.md) instead.

## Read and write messages

`MessageWriter` writes one version 1 message to a stream you own, and
`MessageReader` reads one complete frame. Payloads can be sized or chunked,
and limits bound header, payload and message sizes. Invalid or oversized
input throws `FormatException`.

```csharp
var limits = new MessageReaderLimits(1_000_000, 16_384, 16, 500_000);
Message message = new MessageReader(limits).Read(frame);
```

Read payloads borrow the frame memory, so keep it unchanged while you use the
message. The first payload is always CBOR `arguments`, which may be empty.
See the [Message framing example](../../examples/01-MessageFraming/README.md) and the
[message format](../Requirements/FEAT-0001-Message-Format.md).

## Parse incrementally

`FrameParser`, `HeaderParser` and `MessageParser` accept arbitrary chunks and
report events to a receiver, so you need not buffer a whole frame. Parsing
failures return a `ParseError`; receiver exceptions propagate.

```csharp
var parser = new MessageParser(limits, receiver);
ParseResult result = parser.Parse(chunk);
```

See the [Incremental parsing example](../../examples/02-IncrementalParsing/README.md)
and the [push-parsing requirements](../Requirements/FEAT-0003-Push-Parsing.md).

## Reading a message

```csharp
using Mauve.Rpc.Protocol;

var reader = new MessageReader(new MessageReaderLimits(
    MaxMessageBytes: 1_000_000, MaxHeaderBytes: 16_384,
    MaxPayloadCount: 16, MaxPayloadBytes: 500_000));
Message message = reader.Read(frame);
```

`frame` is a `ReadOnlyMemory<byte>` containing exactly one message. Invalid
frames and limit violations throw `FormatException`. Payload content is a
`ReadOnlySequence<byte>` that borrows
the frame: keep its backing memory alive and unchanged while using the message.
The traceparent is an owned ASCII string; empty means no trace context. The
reader does not validate its W3C semantics or decode CBOR payloads. It rejects
truncated and non-ASCII traceparent values. The writer rejects non-ASCII and
oversized values. Choose resource limits for the application.
Authorization and custom header values may contain sensitive data. The
[message format](../Requirements/FEAT-0001-Message-Format.md) documents the
wire layout and payload conventions.
`MessageTypeCodec.ToString`, `Parse`, and `TryParse` convert between message
types and their case-sensitive wire tokens. The enum's instance `ToString()`
continues to return its member name.

## Writing a message

```csharp
var limits = new MessageReaderLimits(1_000_000, 16_384, 16, 500_000);
var writer = new MessageWriter(outputStream, limits);
var header = new MessageWriterHeader(
    MessageType.Request, FlowId: 42, MessageId: 0, StatusCode: 0,
    TraceParent: "", Target: "example", Authorization: "",
    Headers: [], Payloads: [new PayloadDescriptor("arguments", "cbor")]);
await writer.WriteHeaderAsync(header);
await writer.BeginChunkedPayloadAsync();
await writer.WritePayloadAsync(payloadChunk);
await writer.EndPayloadAsync();
writer.Complete();
```

For a known payload size, use `BeginSizedPayloadAsync(size)` instead. End
each payload explicitly, including empty payloads. The writer does not close
or flush the caller-owned stream. Keep each input buffer unchanged until its
write completes. Discard output if writing fails or the message is incomplete.
Callers match flow and message IDs and apply the flow rules.

## Incremental parsing

`FrameParser`, `HeaderParser`, and `MessageParser` accept arbitrary chunks.
Provide an `IFrameReceiver`, `IHeaderReceiver`, or `IMessageReceiver` to receive
events synchronously. For example, given `limits`, `receiver`, and `chunk`:

```csharp
var parser = new MessageParser(limits, receiver);
ParseResult result = parser.Parse(chunk);
ReadOnlyMemory<byte> unconsumed = chunk[result.BytesConsumed..];
```

Feed more bytes while `result.Status` is `NeedMoreData`. Call `Finish()` when
input ends; incomplete input returns an error code. Completion and errors are
terminal. Parsing failures return `ParseError`; receiver exceptions propagate.
Payload and frame chunks are borrowed only during callbacks. Copy them to keep
them longer. A received header owns its metadata.

The transport supplies the length to `FrameParser`, which does not inspect
frame contents. `MessageParser` leaves bytes after a message unconsumed; its
caller must verify the message ends at the frame boundary. Treat receiver
events as tentative until both checks succeed. `FrameReader`, `HeaderReader`,
and `MessageReader` adapt the push parsers for contiguous memory and throw
`FormatException` for invalid input.
