# 04 - Bidirectional sessions

> Source code: [examples/04-Bidirectional](https://github.com/mauve/Mauve.Rpc/tree/78e7a364ca08594db8281a9dc78669e2bc657059/examples/04-Bidirectional)

Connects two `RpcSession` instances over loopback TCP. Both install a request
handler and both send a request, regardless of which side connected.

```sh
dotnet run --project examples/04-Bidirectional
```

Each peer owns a separate outbound flow ID space, so the two requests can use
the same flow ID concurrently. `RpcClient` is a convenience name for the same
session type; `RpcServer` manages listeners and accepted sessions. See the
[bidirectional tests](https://github.com/mauve/Mauve.Rpc/blob/78e7a364ca08594db8281a9dc78669e2bc657059/tests/Mauve.Rpc.Tests/BidirectionalTests.cs).
