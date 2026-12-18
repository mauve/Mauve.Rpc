# 03 - Request and response

> Source code: [examples/03-RequestResponse](https://github.com/mauve/Mauve.Rpc/tree/78e7a364ca08594db8281a9dc78669e2bc657059/examples/03-RequestResponse)

Starts an `RpcServer` on a loopback TCP port, installs a raw request handler,
and sends two requests with an `RpcClient`: `/hello` returns 200 and a text
body; an unknown target returns 404.

```sh
dotnet run --project examples/03-RequestResponse
```

Non-success statuses are raw responses, not exceptions. There is no implicit
timeout, retry or reconnect. The TCP transport is raw: no encryption,
authentication or authorization, so bind to loopback and do not send sensitive
data. See the [runtime requirements](https://github.com/mauve/Mauve.Rpc/blob/78e7a364ca08594db8281a9dc78669e2bc657059/docs/Requirements/FEAT-0005-Rpc-Runtime.md).
