# Mauve.Rpc features

Mauve.Rpc connects components that share a repository and deployment lifecycle,
not independently evolving services in a general-purpose RPC ecosystem. This
guide describes the application-facing capabilities and links to runnable
examples. Commands run from the repository root with the .NET 11 SDK.
Features that are not implemented are listed under [Planned](#planned).
The [API reference](https://mauve.github.io/Mauve.Rpc/latest/api/Mauve.Rpc.html)
documents every public type.

## Call typed interfaces

Share an `[RpcInterface]` and any `[RpcDataContract]` DTOs between components.
A source generator creates proxies, dispatchers and CBOR codecs at build time,
without reflection. Bind an implementation on one peer and query it from the
other:

```csharp
session.BindInterface<ITools>(new Tools());
ITools tools = await peer.QueryInterfaceAsync<ITools>(token);
```

Both sides must agree on the interface ID, version and schema. A call returning
`RpcCall<TResult, TProgress>` supports typed progress and cancellation; remote
failures throw `RpcRemoteException`. Negotiation is not authorization. See the
[generated bindings example](examples/06-GeneratedBindings/README.md) and
[runtime guide](docs/guides/runtime.md#generated-interface-bindings).

## Connect over TCP or Unix-domain sockets

Transports provide framed connections and listeners. `TcpTransport` uses numeric
IP addresses (IPv6 in brackets) and accepts port zero; `UnixTransport` uses
`unix:///path` endpoints and never unlinks the path for you.

```csharp
var factory = new RpcSessionFactory(new TcpTransportFactory()) { OnError = ReportError };
await using var listener = factory.Listen(new Uri("tcp://127.0.0.1:0/"));
await using var client = await factory.ConnectAsync(listener.Endpoint);
```

Both transports are raw: no encryption, authentication or authorization.
See the [Request and response](examples/03-RequestResponse/README.md) and
[Unix sockets](examples/08-UnixSockets/README.md) examples, and the
[transport requirements](docs/Requirements/FEAT-0004-Socket-Transports.md).

## Send and handle requests

`RpcSessionFactory` creates owning listeners and bidirectional `RpcSession`
objects. Install `OnRequestFlowAsync` to handle incoming requests.
Non-success statuses are raw responses, not exceptions. Without a handler,
incoming requests receive 501.

```csharp
Message response = await client.Request("/hello", "", [], ReadOnlyMemory<byte>.Empty, [], token);
```

No implicit timeout or request retry is provided. Connection reconnect is opt-in
and never replays requests. See the
[Request and response example](examples/03-RequestResponse/README.md) and the
[runtime requirements](docs/Requirements/FEAT-0005-Rpc-Runtime.md).

## Send requests in either direction

After a connection is established, either peer can originate requests,
regardless of which side connected. Each peer has its own outbound flow ID
space, so opposite-direction requests can use the same flow ID concurrently.
Factory `OnConnectedAsync` initializes each physical connection, including after reconnect.

See the [Bidirectional sessions example](examples/04-Bidirectional/README.md).

## Report progress and cancel work

A receiver can send ordered notifications before its final response. The
initiator observes them with `StartRequestAsync`, and can send an explicit
cancel that the receiver may acknowledge with `OnCancelAsync`.

```csharp
RpcRequestFlow flow = await client.StartRequestAsync("/work", "", "", [], default, [], onNotification);
RpcCancelResult cancel = await flow.CancelAsync(default, [], token);
Message final = await flow.Response;
```

A cancel does not end the flow, and a cancellation token cancels only the local
wait. Notification queues are bounded; overflow either fails the flow or drops
notifications and counts them. See the
[Long-running requests example](examples/05-LongRunning/README.md).

## Trace requests

Requests propagate the current W3C `Activity` context, and servers start
activities from the received `traceparent`. The runtime creates no exporter;
subscribe to the `Mauve.Rpc` `ActivitySource` in your application.

See the [Tracing example](examples/07-Tracing/README.md) and the
[tracing requirements](docs/Requirements/FEAT-0007-Distributed-Tracing.md).

## Limit resources

`RpcOptions` configures message, header and payload limits, in-flight requests
per direction, accepted sessions, pending cancellations and notification queue
capacity. Excess outbound requests fail locally; excess inbound requests receive
503 and excess sessions are closed and reported. Choose limits for your
deployment.

## Diagnose a peer

`Mauve.Rpc.Cli` provides a client and server for hand testing. The server
answers `/hello`, `/error` and `/echo`. Its echo exposes complete requests, so
send only non-sensitive data.

```sh
dotnet run --project src/Mauve.Rpc.Cli -- server tcp://127.0.0.1:8080/
dotnet run --project src/Mauve.Rpc.Cli -- client tcp://127.0.0.1:8080/ /hello
```

See the [Diagnostic CLI example](examples/09-DiagnosticCli/README.md) and the
[CLI guide](docs/guides/cli.md).

## Publish with NativeAOT

The protocol library, runtime and CLI target .NET 11 and are NativeAOT
compatible. CI publishes the CLI and a smoke host with NativeAOT on
`linux-x64`, then exercises tracing, typed requests, generated bindings,
long-running flows and real CLI exchanges. Other platforms are not verified.
The optional object-serialization adapter test is JIT-only. See the
[runtime policy](docs/Policies/POL-0001-Runtime-Compatibility-And-Performance.md).

```sh
dotnet publish src/Mauve.Rpc.Cli -c Release -r linux-x64 -p:PublishAot=true -p:MauveAotPublish=true -p:RestoreLockedMode=false -o artifacts/aot
```

## Planned

Session middleware is a [planned requirement](docs/Requirements/Planned/FEAT-0009-Rpc-Middleware.md);
it is not implemented. Native integration for typed CLI arguments is also
[planned](docs/Requirements/Planned/FEAT-0006-Diagnostic-Cli.md).

## Try the examples

The [examples index](examples/README.md) lists every runnable sample.
`scripts/verify-examples.sh` builds, runs and checks them.

For framing, parsing, design records and requirements, see the
[internals index](docs/internals/README.md).
