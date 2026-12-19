# 04 - Bidirectional sessions

> Source code: [examples/04-Bidirectional](https://github.com/mauve/Mauve.Rpc/tree/b07d220909a2897152fa18187e9cc0e366fd8364/examples/04-Bidirectional)

Connects two `RpcSession` instances over loopback TCP. Both install a request
handler and both send a request, regardless of which side connected.

```sh
dotnet run --project examples/04-Bidirectional
```

Each peer owns a separate outbound flow ID space, so the two requests can use
the same flow ID concurrently. `RpcSessionFactory` also provides establishment
and an owning `RpcSessionListener` for accepted sessions. See the
[bidirectional tests](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/tests/Mauve.Rpc.Tests/BidirectionalTests.cs).
