# Mauve.Rpc

Mauve.Rpc lets .NET 11 components communicate over bidirectional RPC. It is
designed primarily for components in the same repository and deployment
lifecycle, where both sides can evolve together, rather than as a general-purpose
RPC framework for independently deployed services.

Use generated C# interface bindings for typed calls, or the lower-level session
API when you need direct control. Either peer can initiate requests. Long-running
calls support progress and cooperative cancellation; tracing integrates with
`Activity`. The runtime supports NativeAOT.

**Security:** The TCP and Unix-domain socket transports do not provide
encryption, authentication, or authorization. Protect connections and authorize
operations in your application and deployment. Use restrictive filesystem
permissions for Unix sockets.

## Get started

Install the runtime, a transport, and the optional typed bindings:

```sh
dotnet add package Mauve.Rpc --version 0.1.0
dotnet add package Mauve.Rpc.Transport.Tcp --version 0.1.0
dotnet add package Mauve.Rpc.Bindings --version 0.1.0
```

For Unix-domain sockets, use `Mauve.Rpc.Transport.Unix` instead of the TCP
package. Define a shared interface and expose an implementation on one peer:

```csharp
using Mauve.Rpc;
using Mauve.Rpc.Bindings;

[RpcInterface("example.tools", version: 1)]
public interface ITools
{
    Task<int> AddAsync(int a, int b, CancellationToken cancellationToken);
}
```

After establishing sessions on both peers:

```csharp
provider.BindInterface<ITools>(new Tools());
ITools tools = await consumer.QueryInterfaceAsync<ITools>(cancellationToken);
int sum = await tools.AddAsync(40, 2, cancellationToken);
```

The source generator creates the proxy and dispatcher at build time. Both peers
must use compatible contracts; negotiation is not authorization. For a complete,
runnable application including session setup and an implementation, see the
[generated bindings example](examples/06-GeneratedBindings/README.md).

## Learn more

- [Features](FEATURES.md): when and how to use sessions, typed calls, progress,
  tracing, and transports.
- [Runtime and typed bindings](docs/guides/runtime.md): detailed usage and
  lifecycle behavior.
- [Examples](examples/README.md): runnable applications.
- [API reference](https://mauve.github.io/Mauve.Rpc/main/api/Mauve.Rpc.html)
  and [documentation site](https://mauve.github.io/Mauve.Rpc/).
- [Package guide](docs/NuGet.README.md) and [diagnostic CLI](docs/guides/cli.md).
- [Internals and contributor documentation](docs/internals/README.md): protocol,
  architecture, requirements, verification, and publishing.
- [llms.txt](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/llms.txt): rules and links for AI coding agents.
