# Mauve.Rpc

An initial .NET 11 RPC project. The protocol library reads version 1 message
frames; message writing and CLI commands are not implemented yet.

- `src/Mauve.Rpc.Protocol`: NativeAOT-compatible message reader.
- `src/Mauve.Rpc.Cli`: NativeAOT-publishable executable referencing Mauve.Cli.
- `tests/Mauve.Rpc.Protocol.Tests`: MSTest / Microsoft.Testing.Platform
  project referencing the protocol library, including deterministic fuzz tests.

The [runtime compatibility and performance policy](docs/Policies/POL-0001-Runtime-Compatibility-And-Performance.md)
sets the .NET 11, NativeAOT and copy-avoidance expectations for contributors.

## Local verification

Install .NET SDK 11.0.100 and a NativeAOT toolchain for your platform. On Linux,
NativeAOT needs a C compiler, linker and development libraries. Then run:

```sh
dotnet tool restore
dotnet restore Mauve.Rpc.slnx --locked-mode
dotnet build Mauve.Rpc.slnx -c Release --no-restore
dotnet test Mauve.Rpc.slnx -c Release --no-build
dotnet tool run governance -- repo validate .
dotnet publish src/Mauve.Rpc.Cli -c Release -r linux-x64 -p:PublishAot=true -p:MauveAotPublish=true -p:RestoreLockedMode=false -o artifacts/aot
./artifacts/aot/Mauve.Rpc.Cli
```

Use the runtime identifier for your machine instead of `linux-x64` when
publishing locally. The AOT publish uses an unlocked, RID-specific restore in
`obj/`; it does not change the checked-in solution lock files. The normal
test run includes a reproducible bounded mutation and random-input fuzz test.

## Reading a message

```csharp
using Mauve.Rpc.Protocol;

var reader = new MessageReader(new MessageReaderLimits(
    MaxMessageBytes: 1_000_000, MaxHeaderBytes: 16_384,
    MaxPayloadCount: 16, MaxPayloadBytes: 500_000));
Message message = reader.Read(frame);
```

`frame` is a `ReadOnlyMemory<byte>` containing exactly one message. Invalid
frames and limit violations throw `FormatException`. Payload content borrows
the frame: keep its backing memory alive and unchanged while using the message.
The 26-byte trace context also borrows the frame. The reader does not decode or
validate CBOR payloads. Choose resource limits appropriate for the application.
Authorization and custom header values may contain sensitive data. The
[message format](docs/Requirements/FEAT-0001-Message-Format.md) documents the
wire layout and payload conventions.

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

The repository is enrolled in Mauve.Governance's `core-requirements` profile.
The installed managed Governance workflows are opt-in; the separate CI workflow
runs repository validation. MTP TRX imports may retain the class rather than
the method as runner identity, so method-level source completeness can remain
unmatched even when requirement outcomes are imported.
