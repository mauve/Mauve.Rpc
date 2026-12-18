# 04 - Bidirectional sessions

Connects two `RpcSession` instances over loopback TCP. Both install a request
handler and both send a request, regardless of which side connected.

```sh
dotnet run --project examples/04-Bidirectional
```

Each peer owns a separate outbound flow ID space, so the two requests can use
the same flow ID concurrently. `RpcClient` is a convenience name for the same
session type; `RpcServer` manages listeners and accepted sessions. See the
[bidirectional tests](../../tests/Mauve.Rpc.Tests/BidirectionalTests.cs).
