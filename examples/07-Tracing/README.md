# 07 - Distributed tracing

Subscribes to the `Mauve.Rpc` `ActivitySource`, makes a request inside an
ambient W3C `Activity`, and prints the client and server activities and the
propagated `traceparent`.

```sh
dotnet run --project examples/07-Tracing
```

The runtime creates no listener or exporter, so applications configure their
own tracing subscriptions. Overloads that accept an explicit `traceParent`
string keep exact explicit-string behavior. See the
[tracing requirements](../../docs/Requirements/FEAT-0007-Distributed-Tracing.md).
