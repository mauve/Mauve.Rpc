# 09 - Diagnostic CLI

> Source code: [examples/09-DiagnosticCli](https://github.com/mauve/Mauve.Rpc/tree/b07d220909a2897152fa18187e9cc0e366fd8364/examples/09-DiagnosticCli)

`Mauve.Rpc.Cli` is a NativeAOT-publishable client and server for exercising a
peer. This example uses it directly; it has no separate source folder.

Start a server in one terminal:

```sh
dotnet run --project src/Mauve.Rpc.Cli -- server tcp://127.0.0.1:8080/
```

Send requests from another:

```sh
dotnet run --project src/Mauve.Rpc.Cli -- client tcp://127.0.0.1:8080/ /hello
dotnet run --project src/Mauve.Rpc.Cli -- client tcp://127.0.0.1:8080/ /echo "some text"
dotnet run --project src/Mauve.Rpc.Cli -- client tcp://127.0.0.1:8080/ /error
```

Stop the server with Ctrl+C. Unix endpoints use `unix:///path/to/rpc.sock`.

**Warning:** `/echo` prints authorization, custom headers and complete
payloads. Never send sensitive data to this diagnostic server; its transports
are raw and unauthenticated. The [CLI requirements](https://github.com/mauve/Mauve.Rpc/blob/b07d220909a2897152fa18187e9cc0e366fd8364/docs/Requirements/FEAT-0006-Diagnostic-Cli.md)
define targets, output escaping and exit codes.
