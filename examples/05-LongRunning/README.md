# 05 - Long-running requests

> Source code: [examples/05-LongRunning](https://github.com/mauve/Mauve.Rpc/tree/8593a795c3796b62cf83ce67db29079c311f717d/examples/05-LongRunning)

A server handler sends notifications before its final response. The client
starts the flow with `StartRequestAsync`, observes ordered notifications and
sends an explicit cancel, which the server acknowledges with 201.

```sh
dotnet run --project examples/05-LongRunning
```

A cancel response does not end the flow; notifications can continue until the
final response. Applications own cancellation authorization and semantics. A
cancellation token cancels only the local wait. See
[long-running requests](../../index.md#long-running-requests).
