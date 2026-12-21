# 05 - Long-running requests

A server handler sends notifications before its final response. The client
starts the flow with `StartRequestAsync`, observes ordered notifications and
sends an explicit cancel, which the server acknowledges with 201.

```sh
dotnet run --project examples/05-LongRunning
```

A cancel response does not end the flow; notifications can continue until the
final response. Applications own cancellation authorization and semantics. A
cancellation token cancels only the local wait. See
[long-running requests](../../docs/guides/runtime.md#long-running-requests).
