# 08 - Unix-domain sockets

> Source code: [examples/08-UnixSockets](https://github.com/mauve/Mauve.Rpc/tree/8593a795c3796b62cf83ce67db29079c311f717d/examples/08-UnixSockets)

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
[socket transport requirements](https://github.com/mauve/Mauve.Rpc/blob/8593a795c3796b62cf83ce67db29079c311f717d/docs/Requirements/FEAT-0004-Socket-Transports.md).
