# 08 - Unix-domain sockets

> Source code: [examples/08-UnixSockets](https://github.com/mauve/Mauve.Rpc/tree/61ad4bd2f9408b007fc638105b8f7063c407760c/examples/08-UnixSockets)

Runs the same request flow as the TCP examples over a Unix-domain socket in a
private temporary directory.

```sh
dotnet run --project examples/08-UnixSockets
```

The example exits with an error where Unix-domain sockets are unsupported.
Unix listeners never unlink endpoint paths, even on disposal: remove your own
stale socket after verifying shutdown and ownership. A pre-existing path makes
bind fail. Unix sockets are raw transports with no authentication; protect the
directory with file-system permissions. See the
[socket transport requirements](https://github.com/mauve/Mauve.Rpc/blob/61ad4bd2f9408b007fc638105b8f7063c407760c/docs/Requirements/FEAT-0004-Socket-Transports.md).
