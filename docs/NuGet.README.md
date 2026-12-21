# Mauve.Rpc NuGet packages

Mauve.Rpc is a .NET 11 bidirectional RPC runtime for components that share a
repository and deployment lifecycle, not a general-purpose RPC framework for
independently deployed services. Its packages target `net11.0`.

Install the runtime and a transport implementation:

```sh
dotnet add package Mauve.Rpc --version 0.1.0
dotnet add package Mauve.Rpc.Transport.Tcp --version 0.1.0
```

For Unix-domain sockets, use `Mauve.Rpc.Transport.Unix` instead. For generated
interface bindings, add `Mauve.Rpc.Bindings`; it includes the source generator
and depends on the runtime.

| Package | Purpose |
| --- | --- |
| `Mauve.Rpc` | Session and request runtime |
| `Mauve.Rpc.Protocol` | Message framing and parsing |
| `Mauve.Rpc.Transport` | Shared transport abstractions |
| `Mauve.Rpc.Transport.Tcp` | TCP transport |
| `Mauve.Rpc.Transport.Unix` | Unix-domain socket transport |
| `Mauve.Rpc.Bindings` | Generated interface bindings and CBOR codecs |

See the [documentation site](https://mauve.github.io/Mauve.Rpc/) for usage
guides, examples, and API reference.
