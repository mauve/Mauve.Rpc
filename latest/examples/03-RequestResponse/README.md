# 03 - Request and response

> Source code: [examples/03-RequestResponse](https://github.com/mauve/Mauve.Rpc/tree/b07d220909a2897152fa18187e9cc0e366fd8364/examples/03-RequestResponse)

Starts a factory-owned listener on a loopback TCP port, installs a raw request handler,
and sends two requests with an `RpcSession`: `/hello` returns 200 and a text
body; an unknown target returns 404.

```sh
dotnet run --project examples/03-RequestResponse
```

Non-success statuses are raw responses, not exceptions. There is no implicit
timeout, retry or reconnect. The TCP transport is raw: no encryption,
authentication or authorization, so bind to loopback and do not send sensitive
data. See the [runtime requirements](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/Requirements/FEAT-0005-Rpc-Runtime.md).
