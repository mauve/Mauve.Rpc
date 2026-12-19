# 07 - Distributed tracing

> Source code: [examples/07-Tracing](https://github.com/mauve/Mauve.Rpc/tree/b07d220909a2897152fa18187e9cc0e366fd8364/examples/07-Tracing)

Subscribes to the `Mauve.Rpc` `ActivitySource`, makes a request inside an
ambient W3C `Activity`, and prints the client and server activities and the
propagated `traceparent`.

```sh
dotnet run --project examples/07-Tracing
```

The runtime creates no listener or exporter, so applications configure their
own tracing subscriptions. Overloads that accept an explicit `traceParent`
string keep exact explicit-string behavior. See the
[tracing requirements](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/Requirements/FEAT-0007-Distributed-Tracing.md).
