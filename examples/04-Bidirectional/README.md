# 04 - Bidirectional sessions

> Source code: [examples/04-Bidirectional](https://github.com/mauve/Mauve.Rpc/tree/3e64dc0a6172fd17a7f86c9127cfc8b897932bd3/examples/04-Bidirectional)

Connects two `RpcSession` instances over loopback TCP. Both install a request
handler and both send a request, regardless of which side connected.

```sh
dotnet run --project examples/04-Bidirectional
```

Each peer owns a separate outbound flow ID space, so the two requests can use
the same flow ID concurrently. `RpcClient` is a convenience name for the same
session type; `RpcServer` manages listeners and accepted sessions. See the
[bidirectional tests](https://github.com/mauve/Mauve.Rpc/blob/3e64dc0a6172fd17a7f86c9127cfc8b897932bd3/tests/Mauve.Rpc.Tests/BidirectionalTests.cs).
