# Diagnostic CLI

```sh
dotnet run --project src/Mauve.Rpc.Cli -- server tcp://127.0.0.1:8080/
dotnet run --project src/Mauve.Rpc.Cli -- client tcp://127.0.0.1:8080/ /hello
dotnet run --project src/Mauve.Rpc.Cli -- client tcp://127.0.0.1:8080/ /echo "some text"
dotnet run --project src/Mauve.Rpc.Cli -- server unix:///tmp/my-rpc.sock
dotnet run --project src/Mauve.Rpc.Cli -- client unix:///tmp/my-rpc.sock /error
```

Server targets: `/hello` returns status 200 and `hello`; `/error` returns 500;
`/echo` returns 200 with a JSON text description of every message field and
base64 payload bytes (413 if the description exceeds response limits).
Other targets return 404. The client prints status and payloads and exits
nonzero on non-2xx or local errors. Its optional UTF-8 `text/plain` payload is
named `body` and follows empty CBOR arguments; an explicitly empty string still
creates the second payload. Output escapes terminal control characters.

**Warning:** `/echo` exposes authorization, custom headers, and complete payloads.
Never send sensitive data to this diagnostic server. Both transports are raw:
no encryption, authentication, or authorization enforcement.

Use Ctrl+C to stop the server. Unix listeners never unlink endpoint paths,
including on disposal: remove your own stale socket after verifying shutdown
and ownership. Pre-existing paths cause bind to fail; no automatic deletion is
attempted. Prefer private directories to shared temporary paths.
TCP URLs require numeric IP addresses (IPv6 uses brackets); URL paths are not
message targets. Listeners accept port zero and print their actual endpoint.
