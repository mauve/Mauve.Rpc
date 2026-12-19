# Mauve.Rpc

A .NET 11 RPC runtime and diagnostic CLI using version 1 message frames.

- `src/Mauve.Rpc.Protocol`: NativeAOT-compatible message reader and writer.
- `src/Mauve.Rpc`: session factories, listeners, and serializer-neutral request APIs.
- `src/Mauve.Rpc.Bindings`: optional generated C# interface bindings and CBOR codecs.
- `tools/Mauve.Rpc.Generators`: compile-time proxy, dispatcher and codec generator.
- `src/Mauve.Rpc.Transport`: shared framed connection and listener interfaces.
- `src/Mauve.Rpc.Transport.Tcp`: raw TCP.
- `src/Mauve.Rpc.Transport.Unix`: raw Unix-domain sockets.
- `src/Mauve.Rpc.Cli`: NativeAOT-publishable client/server using Mauve.Cli.
- `tests/Mauve.Rpc.Protocol.Tests`: MSTest / Microsoft.Testing.Platform
  project referencing the protocol library, including deterministic fuzz tests.
- `tests/Mauve.Rpc.Tests`: real sockets, framing, and concurrent request tests.
- `tests/Mauve.Rpc.Cli.Tests`: CLI process tests and a JIT-only generated CBOR example.
- `tests/Mauve.Rpc.Smoke`: executable shared by process tests and native verification.

The [runtime compatibility and performance policy](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/Policies/POL-0001-Runtime-Compatibility-And-Performance.md)
sets the .NET 11, NativeAOT and copy-avoidance expectations for contributors.

## Learn more

- [FEATURES.md](FEATURES.md): every capability, each linked to a runnable example.
- [examples/](examples/README.md): self-contained, tested example applications.
- [API reference](https://mauve.github.io/Mauve.Rpc/main/api/Mauve.Rpc.html):
  generated documentation for every public type.
- [Documentation site](https://mauve.github.io/Mauve.Rpc/): rendered guides and API
  reference, with a version picker (`/main/` is the preview of this branch).
- [llms.txt](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/llms.txt): rules and links for AI coding agents.

## NuGet packages

The six library packages target .NET 11. Install the runtime with a transport:

```sh
dotnet add package Mauve.Rpc --version 0.1.0
dotnet add package Mauve.Rpc.Transport.Tcp --version 0.1.0
```

Use `Mauve.Rpc.Transport.Unix` for Unix-domain sockets and
`Mauve.Rpc.Bindings` for generated interface bindings. See the [package
guide](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/NuGet.README.md) for all package IDs and [release
instructions](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/releasing.md).

## Local verification

Install .NET SDK 11.0.100 and a NativeAOT toolchain for your platform. On Linux,
NativeAOT needs a C compiler, linker and development libraries. Then run:

```sh
dotnet tool restore
dotnet restore Mauve.Rpc.slnx --locked-mode
dotnet build Mauve.Rpc.slnx -c Release --no-restore
dotnet test --solution Mauve.Rpc.slnx -c Release --no-build
dotnet tool run governance -- repo validate .
dotnet publish src/Mauve.Rpc.Cli -c Release -r linux-x64 -p:PublishAot=true -p:MauveAotPublish=true -p:RestoreLockedMode=false -o artifacts/aot
dotnet publish tests/Mauve.Rpc.Smoke -c Release -r linux-x64 -p:PublishAot=true -p:MauveAotPublish=true -p:RestoreLockedMode=false -o artifacts/smoke-aot
./artifacts/smoke-aot/Mauve.Rpc.Smoke "$(pwd)/artifacts/aot/Mauve.Rpc.Cli"
bash scripts/verify-examples.sh
bash scripts/verify-docs.sh
```

`scripts/verify-examples.sh` runs every example and checks its output.
`scripts/verify-docs.sh` builds the documentation site (needs `python3`, `jq`
and network access to restore DocFX) and checks versioned publishing in a
scratch Pages tree. See [Documentation publishing](#documentation-publishing).

Use the runtime identifier for your machine instead of `linux-x64` when
publishing locally. The AOT publish uses an unlocked, RID-specific restore in
`obj/`; it does not change the checked-in solution lock files. The normal
test run includes a reproducible bounded mutation and random-input fuzz test.
The smoke host checks automatic trace propagation and sampled client/server
Activity parentage in-process, then checks actual CLI exchanges over both
transports, the generic request injection boundary, and a long-running flow,
and shuts down its server processes. It also exercises negotiated interfaces
across a separate contract assembly, generated DTO codecs, reverse calls,
ordered progress and explicit cancellation. It requires Unix-domain socket
support. A native publish alone is not execution evidence.

## Documentation publishing

The site at <https://mauve.github.io/Mauve.Rpc/> is built by DocFX from
`README.md`, `FEATURES.md`, the example READMEs and the XML documentation of the
runtime assemblies, using `scripts/build-docs.sh` and `eng/docs/`. The
`Publish documentation` workflow (`.github/workflows/docs.yml`) pushes to the
`gh-pages` branch when the repository variable `DOCS_HOSTED_ENABLED` is `true`:

- a push to `main` publishes the `/main/` preview;
- a published release `vX.Y.Z` publishes `/X.Y.Z/` and refreshes `/latest/` and the
  root mirror (the newest stable version, else the newest prerelease);
- a manual run with a release `tag` backfills an existing version.

Build one version locally with
`bash scripts/build-docs.sh --version main --out artifacts/docs`; the site is
written to `artifacts/docs/site`. GitHub Pages must serve the `gh-pages` branch
from `/`.

## CLI

```sh
dotnet run --project src/Mauve.Rpc.Cli -- server tcp://127.0.0.1:8080/
dotnet run --project src/Mauve.Rpc.Cli -- client tcp://127.0.0.1:8080/ /hello
dotnet run --project src/Mauve.Rpc.Cli -- client tcp://127.0.0.1:8080/ /echo "some text"
dotnet run --project src/Mauve.Rpc.Cli -- server unix:///tmp/my-rpc.sock
dotnet run --project src/Mauve.Rpc.Cli -- client unix:///tmp/my-rpc.sock /error
```

Server targets: `/hello` returns status 200 and `hello`; `/error` returns 500;
`/echo` returns 200 with a JSON text description of every message field and
base64 payload bytes (413 if the description exceeds response limits).
Other targets return 404. The client prints status and payloads and exits
nonzero on non-2xx or local errors. Its optional UTF-8 `text/plain` payload is
named `body` and follows empty CBOR arguments; an explicitly empty string still
creates the second payload. Output escapes terminal control characters.

**Warning:** `/echo` exposes authorization, custom headers, and complete payloads.
Never send sensitive data to this diagnostic server. Both transports are raw:
no encryption, authentication, or authorization enforcement.

Use Ctrl+C to stop the server. Unix listeners never unlink endpoint paths,
including on disposal: remove your own stale socket after verifying shutdown
and ownership. Pre-existing paths cause bind to fail; no automatic deletion is
attempted. Prefer private directories to shared temporary paths.
TCP URLs require numeric IP addresses (IPv6 uses brackets); URL paths are not
message targets. Listeners accept port zero and print their actual endpoint.

## Runtime requests

```csharp
using Mauve.Rpc;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport.Tcp;

var factory = new RpcSessionFactory(new TcpTransportFactory());
await using var client = await factory.ConnectAsync(
    new Uri("tcp://127.0.0.1:8080/"), cancellationToken);
Message response = await client.Request(
    target: "/hello", authorization: "", traceParent: "", headers: [],
    arguments: ReadOnlyMemory<byte>.Empty, otherPayloads: [],
    cancellationToken: cancellationToken);
```

Import `Mauve.Rpc.Protocol` for `Message` and `Payload`. The raw overload accepts
already-serialized CBOR bytes without decoding them; empty means omitted
arguments. Use `ReadOnlyMemory<byte>` explicitly to select the raw overload.
For typed arguments, configure `RpcSessionFactory.Serializer`, then call
`Request<T>` with the same headers and payload list. The runtime has no CBOR
serializer dependency. Null typed arguments omit arguments without requiring a
serializer; non-null values without one fail before sending.

Automatic raw and typed overloads omit the `traceParent` argument and propagate
the current usable W3C `Activity` context. Existing overloads that accept
`traceParent` keep exact explicit-string behavior, including invalid values and
responses that echo the request value. The runtime creates no listener or
exporter and applications configure tracing subscriptions themselves.

After establishment, connections are **bidirectional**: either peer may request
or respond, regardless of which side connected or accepted. `RpcSession` owns
both request overloads, response correlation, inbound dispatch, and disposal.
`RpcSessionFactory` establishes sessions; `RpcSessionListener` manages
listeners and accepted-session initialization.
You can also construct `RpcSession` directly from any connected transport.

Each peer's outbound flow IDs are unique among its active flows. IDs can be
reused after completion. Opposite-direction
requests may use the same flow ID concurrently; pending outbound flows and
active inbound flows are separate. Requests use message ID zero. Notifications
and final responses use that same ID. Concurrent flows may finish out of order.
Non-success statuses remain raw responses, not exceptions. No implicit timeout,
or request retry is provided. Reconnect is opt-in. Canceling a sent request's local wait
leaves its capacity slot occupied until reply or disconnect. A canceled partial
write closes the connection and fails outstanding requests.

`factory.Listen(uri)` or `factory.Listen(transportListener)` returns a running
`RpcSessionListener` that owns its listener and accepted connections. Configure
factory `OnError` and `ConfigureSession` before listening, install
`session.OnRequestFlowAsync`, observe listener `Completion` and dispose to stop.
The handler receives each request as an `RpcIncomingRequestFlow`, with methods
to send notifications and its final response. For requests that need no
notifications, send the final response directly. It must honor cancellation
and await one final response. The same handler is available on any
a directly constructed `RpcSession`; constructor parameters let you install it
before any incoming request is dispatched. Without a handler, incoming requests
receive 501, while outbound requests continue to work.
With an error observer, failures or missing responses are reported and produce
a safe 500 when possible. Without an observer, handler failures fault the
session rather than disappearing. Responses automatically preserve request
ID, target, and trace context but not authorization.

Request handlers can await further requests back to the peer: the receive loop
keeps processing responses while handlers run. Factory `OnConnectedAsync`
callback may also send and await requests, including typed ones using the
configured serializer. Incoming application handlers wait until that
initialization callback finishes, but responses do not.

`RpcOptions` configures message limits and concurrency. Defaults are 16 MiB per
message, 64 KiB per header, 16 payloads, 8 MiB per payload, 64 in-flight requests
per direction/session, and 128 accepted sessions. Excess outbound requests fail
locally; excess inbound requests receive 503 and excess accepted sessions are
closed and reported.
Inbound capacity tracks unfinished callbacks, including work after a response
has been written; receipt of a response does not imply the peer's callback has
already returned.
Overload replies have a separate queue bounded by the in-flight request limit;
if it fills before writes complete, the session closes with an error.
Tune the aggregate memory budget for your deployment. Outbound messages are
buffered before sending; received messages retain GC-owned frame memory and
remain valid after disposal. Keep send buffers unchanged until transmission.
Observe `RpcSession.Completion`; terminal connection errors also propagate through
disposal. Clean peer EOF with no pending requests completes normally.

### Establishment and reconnect

Configure an explicit list of TCP, Unix or custom `ITransportFactory` providers.
URI resolution rejects unsupported or ambiguous registrations. Direct
`ConnectAsync(transportConnection)` and `Listen(transportListener)` bypass
resolution and transfer ownership. A reusable `RpcConnector` must return a fresh
connection for each successful attempt.

`ConnectAsync` starts automatically and waits for the first successful
initialization. Its cancellation token cancels startup, not the returned
session. For manual startup, use `CreateSession(uri)`, attach `Disconnected`
observers, call `Start()` once and await `FirstReady`. Direct `new RpcSession`
construction still auto-starts. Factory `ConfigureSession` runs once before
traffic; `OnConnectedAsync(session, connectionToken)` runs on every connection.
Configuration failures surface through startup readiness and completion; owned
connections are cleaned up asynchronously without blocking `CreateSession`.
Both peers must avoid awaiting each other's gated handlers during initialization.

Set `Reconnect = new RpcReconnectOptions()` to enable bounded connection retry:
five retries, exponential delays from 250 ms capped at 10 s, jitter between half
and full delay, and budget reset after 30 s continuously Ready. Only transient
transport failures and peer EOF trigger retries. Accepted or directly supplied
connections are one-shot. Requests fail immediately while offline; pending calls
fail on disconnect and are never replayed.

The same `RpcSession` survives reconnect, but its physical connection does not.
Rebind local interfaces during `OnConnectedAsync` and obtain fresh remote proxies.
Old proxies, exports and flows remain tied to the old connection and fail locally.
`Completion` spans all attempts; `Disconnected` reports the reason, error and
retry decision after each connection's cleanup. Optional transport close signals
complement receive EOF and send/read failures without another reader.

**Breaking migration:** `RpcClient` and `RpcServer` are removed. Replace them with
factory connect/listen calls, dispose listeners instead of canceling server runs,
and regenerate binding consumers. See
[ADR-008](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/Architecture/ADR-008-Session-Establishment-And-Reconnect.md).

### Long-running requests

The initiator sends `req`; the receiver may send `not` notifications before
its final `res`. Either connected peer can be the initiator. Configure
`OnRequestFlowAsync` to receive every request and use `NotifyAsync(0, ...)` and
`RespondAsync(...)` on its `RpcIncomingRequestFlow`. Notifications are optional;
ordinary immediate replies use the same handler and send only a final response.
Configure `OnCancelAsync` to
inspect a `can` and optionally respond with `201` or a status from `300` to
`499`. Applications own cancellation authorization and payload semantics.

```csharp
RpcRequestFlow flow = await client.StartRequestAsync(
    "/long", "", "", [], ReadOnlyMemory<byte>.Empty, [],
    onNotification: (message, token) => HandleNotificationAsync(message, token),
    cancellationToken: cancellationToken);
RpcCancelResult cancel = await flow.CancelAsync(ReadOnlyMemory<byte>.Empty, [], cancellationToken);
Message final = await flow.Response;
```

Each explicit cancel has its own message ID and optional payload. A cancel
response does not end the flow; notifications can continue. If the final
response arrives first, the cancel result has `Cancelled == true` and no
response. A cancellation token cancels only the local wait, not remote work.
Notifications are delivered in order before `Response` completes. The
application chooses whether queue overflow fails the flow or drops notifications;
`DroppedNotifications` exposes losses. `NotificationQueueCapacity` and
`MaxPendingCancellationsPerFlow` bound per-flow work. Handlers and notification
callbacks must honor the session cancellation token.
When no notification callback is supplied, notifications are discarded and
counted in `DroppedNotifications`.
Ordered transports separate successive uses of a flow ID. Once an ID is reused,
the wire format cannot identify a nonconforming late message from its earlier flow.

### Optional object serialization

The [Dahomey adapter example](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/tests/Mauve.Rpc.Cli.Tests/DahomeyArgumentSerializer.cs)
and [generated DTO tests](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/tests/Mauve.Rpc.Cli.Tests/CliTests.cs) are **JIT-only**.
Dahomey.Cbor 1.28.0 generated contexts still produce trimming/AOT errors in the
verified path. The dependency is confined to tests, not the runtime or production
CLI; no warnings are suppressed. Native integration remains
[planned](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/Requirements/Planned/FEAT-0006-Diagnostic-Cli.md).
The CLI command intentionally takes no typed arguments, so it requires no object
serializer. Applications can supply their own serializer or pre-serialized bytes.

## Generated interface bindings

Reference `Mauve.Rpc.Bindings` for typed proxies and implementation dispatch.
Its package includes the source generator; when using project references, also
reference `tools/Mauve.Rpc.Generators` with `OutputItemType="Analyzer"` and
`ReferenceOutputAssembly="false"` in the project defining your contracts.
The raw runtime does not acquire a CBOR dependency.

```csharp
using Mauve.Rpc;

using Mauve.Rpc;
using Mauve.Rpc.Bindings;

[RpcInterface("example.tools", version: 1)]
public interface ITools
{
    Task<int> DoThingAsync(int a, string b, float c, CancellationToken ct);
    Task<RpcCall<string, int>> BuildAsync(string name, CancellationToken ct);
}

// Expose an implementation on either established peer:
session.BindInterface<ITools>(new Tools());

// On the opposite peer:
ITools tools = await session.QueryInterfaceAsync<ITools>(ct);
int value = await tools.DoThingAsync(1, "two", 3f, ct);
```

Every query invokes `/builtin/0/queryinterface`, negotiating the explicit ID,
positive version and exact generated schema fingerprint. A changed wire schema
needs a new version, even for additive methods. Namespace, assembly version,
parameter names and declaration order do not affect compatibility.
Negotiation is not authorization: binding exposes its method targets directly.
Only bind implementations that the connected peer is allowed to invoke.

Use the query overload accepting `RpcBindingOptions` to supply authorization,
an ASCII traceparent string and headers for negotiation and subsequent proxy calls. Options
are snapshotted. Bindings remain subject to the raw transport's lack of security.
Install bindings before awaiting outbound queries during session initialization;
two unfinished initialization callbacks must not mutually await gated queries.
Application code owns implementation instances and observes session failures.
Raw handlers continue receiving unrelated requests and cancellation messages.

The generator supports Task/ValueTask methods, primitive numbers, booleans,
characters, strings, byte arrays, enums, nullable values, arrays and `List<T>`.
At most one trailing `CancellationToken` is allowed and is never serialized.
Explicit DTOs use required positive numeric member IDs:

```csharp
[RpcDataContract]
public sealed class WorkItem
{
    [RpcMember(1)] public int Id { get; init; }
    [RpcMember(2)] public string? Label { get; init; }
}
```

DTOs require accessible parameterless construction and writable/init properties,
or a supported positional record constructor. Members remain required even when
nullable. Unsupported shapes, recursive DTOs, generics and overloaded method
targets fail compilation rather than falling back to reflection.
Generated codecs reject malformed, duplicate, missing, unknown and trailing
values. Depth is bounded to 64 and collections to 65,536 entries, also subject
to the configured payload byte budget. No reflection serializer is used.
The [binding design](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/Architecture/ADR-005-Generated-Interface-Bindings.md)
describes buffering and compatibility tradeoffs.

### Interface-valued results

A method returning `Task<T>`, `ValueTask<T>` or `Task<RpcCall<T, TProgress>>`,
where `T` is another `[RpcInterface]`, exports the returned implementation on
the current session and gives the caller a proxy for that instance. No global
binding or extra query is needed. Interfaces are not supported as arguments,
progress or DTO members. Exports last until the physical connection ends and are bounded
by `RpcOptions.MaxInterfaceExports` (default 1024; exhaustion returns status
503). The runtime never disposes your implementation. See
[ADR-007](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/Architecture/ADR-007-Interface-Result-References.md).

### Typed long-running calls

```csharp
await using RpcCall<string, int> call = await tools.BuildAsync("release", ct);
Task progress = ShowProgressAsync(call.Progress, ct);
string artifact = await call.Completion.WaitAsync(ct);
await progress;

// Independently, while the call is active:
// RpcCancelResult cancel = await call.CancelAsync(ct);
```

The first await returns after sending, not after remote acknowledgement.
Read `Progress` concurrently with `Completion`; the sequence permits one
consumer. Both the raw notification queue and typed progress queue are bounded
by `NotificationQueueCapacity`. Overflow fails the call, not unrelated flows.
Completion waits for accepted progress to be decoded and queued, not consumed.
Disposing a handle stops local observation and discards later progress; it does
not send cancellation or release a still-active wire flow's capacity.

Receiver implementations create deferred operations, executed and awaited by
the generated dispatcher rather than launched as background tasks:

```csharp
public Task<RpcCall<string, int>> BuildAsync(string name, CancellationToken ct)
{
    ct.ThrowIfCancellationRequested();
    return Task.FromResult(RpcCall.Run<string, int>(async context =>
    {
        await context.ReportAsync(10);
        await Task.Delay(100, context.CancellationToken);
        await context.ReportAsync(100);
        return name + ".zip";
    }));
}
```

Explicit `CancelAsync` sends a `can`; a valid empty cancel requests cooperative
receiver cancellation and may receive 201. This does not complete the flow or
guarantee the work stopped. Observed cancellation ends with status 499, surfaced
as `RpcRemoteException`. An implementation that ignores cancellation can still
finish normally. Tokens cancel local waits only; use `Completion.WaitAsync(ct)`
for a cancelable local completion wait.

Typed non-success responses throw `RpcRemoteException` with `StatusCode`.
Absent or incompatible interfaces throw `RpcInterfaceNotSupportedException`.
Implementation errors follow the existing error observer/safe-500 behavior.
There are no automatic retries, implicit timeouts, durable jobs or reconnects.
Native verification must execute generated codecs and flows, not merely publish
an unused dependency.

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
[message format](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/Requirements/FEAT-0001-Message-Format.md) documents the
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

The repository is enrolled in Mauve.Governance's `core-requirements` profile.
The installed managed Governance workflows are opt-in; the separate CI workflow
runs repository validation. MTP TRX imports may retain the class rather than
the method as runner identity, so method-level source completeness can remain
unmatched even when requirement outcomes are imported.
