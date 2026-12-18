# 06 - Generated interface bindings

> Source code: [examples/06-GeneratedBindings](https://github.com/mauve/Mauve.Rpc/tree/3e64dc0a6172fd17a7f86c9127cfc8b897932bd3/examples/06-GeneratedBindings)

Defines an `[RpcInterface]` with an explicit `[RpcDataContract]` DTO, binds an
implementation on one session and queries a typed proxy from the other. It
shows a unary call, a DTO round trip, typed progress with `RpcCall`, and a
remote failure surfacing as `RpcRemoteException`.

```sh
dotnet run --project examples/06-GeneratedBindings
```

The generator runs at build time; there is no reflection serializer. Querying
negotiates the explicit interface ID, version and exact schema fingerprint, so
a changed wire schema needs a new version. Negotiation is not authorization:
bind only implementations the connected peer may invoke. This example is not
published with NativeAOT; see the [binding design](https://github.com/mauve/Mauve.Rpc/blob/3e64dc0a6172fd17a7f86c9127cfc8b897932bd3/docs/Architecture/ADR-005-Generated-Interface-Bindings.md)
and [requirements](https://github.com/mauve/Mauve.Rpc/blob/3e64dc0a6172fd17a7f86c9127cfc8b897932bd3/docs/Requirements/FEAT-0008-Generated-Interface-Bindings.md).
