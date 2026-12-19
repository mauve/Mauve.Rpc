# 04 - Bidirectional sessions

> Source code: [examples/04-Bidirectional](https://github.com/mauve/Mauve.Rpc/tree/v0.1.0/examples/04-Bidirectional)

Connects two `RpcSession` instances over loopback TCP. Both install a request
handler and both send a request, regardless of which side connected.

```sh
dotnet run --project examples/04-Bidirectional
```

Each peer owns a separate outbound flow ID space, so the two requests can use
the same flow ID concurrently. `RpcSessionFactory` also provides establishment
and an owning `RpcSessionListener` for accepted sessions. See the
[bidirectional tests](https://github.com/mauve/Mauve.Rpc/blob/v0.1.0/tests/Mauve.Rpc.Tests/BidirectionalTests.cs).
