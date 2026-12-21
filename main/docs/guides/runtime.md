# Runtime and typed bindings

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
[ADR-008](../Architecture/ADR-008-Session-Establishment-And-Reconnect.md).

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

The [Dahomey adapter example](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Cli.Tests/DahomeyArgumentSerializer.cs)
and [generated DTO tests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Cli.Tests/CliTests.cs) are **JIT-only**.
Dahomey.Cbor 1.28.0 generated contexts still produce trimming/AOT errors in the
verified path. The dependency is confined to tests, not the runtime or production
CLI; no warnings are suppressed. Native integration remains
[planned](../Requirements/Planned/FEAT-0006-Diagnostic-Cli.md).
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
The [binding design](../Architecture/ADR-005-Generated-Interface-Bindings.md)
describes buffering and compatibility tradeoffs.

### Interface-valued results

A method returning `Task<T>`, `ValueTask<T>` or `Task<RpcCall<T, TProgress>>`,
where `T` is another `[RpcInterface]`, exports the returned implementation on
the current session and gives the caller a proxy for that instance. No global
binding or extra query is needed. Interfaces are not supported as arguments,
progress or DTO members. Exports last until the physical connection ends and are bounded
by `RpcOptions.MaxInterfaceExports` (default 1024; exhaustion returns status
503). The runtime never disposes your implementation. See
[ADR-007](../Architecture/ADR-007-Interface-Result-References.md).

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
