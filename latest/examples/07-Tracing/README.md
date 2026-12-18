# 07 - Distributed tracing

> Source code: [examples/07-Tracing](https://github.com/mauve/Mauve.Rpc/tree/a34238d535bdb8883e5becaa7d35d667408e720a/examples/07-Tracing)

Subscribes to the `Mauve.Rpc` `ActivitySource`, makes a request inside an
ambient W3C `Activity`, and prints the client and server activities and the
propagated `traceparent`.

```sh
dotnet run --project examples/07-Tracing
```

The runtime creates no listener or exporter, so applications configure their
own tracing subscriptions. Overloads that accept an explicit `traceParent`
string keep exact explicit-string behavior. See the
[tracing requirements](https://github.com/mauve/Mauve.Rpc/blob/a34238d535bdb8883e5becaa7d35d667408e720a/docs/Requirements/FEAT-0007-Distributed-Tracing.md).
