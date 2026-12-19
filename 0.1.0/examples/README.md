# Examples

Each folder is a small console application that runs in-process on loopback
(or a private Unix socket) and exits. Run examples from the repository root.

| Example | What it shows |
| --- | --- |
| [Message framing](01-MessageFraming/README.md) | Write a frame with `MessageWriter`, read it with `MessageReader` and reject truncated input |
| [Incremental parsing](02-IncrementalParsing/README.md) | Feed arbitrary chunks to `MessageParser` and observe receiver events |
| [Request and response](03-RequestResponse/README.md) | `RpcSessionFactory`, an owning listener, a raw handler and non-success statuses over TCP |
| [Bidirectional sessions](04-Bidirectional/README.md) | Both peers handle and send requests with independent flow ID spaces |
| [Long-running requests](05-LongRunning/README.md) | Ordered notifications, explicit cancellation and a final response |
| [Generated bindings](06-GeneratedBindings/README.md) | Typed proxies, DTOs, typed progress and remote errors without reflection |
| [Tracing](07-Tracing/README.md) | Automatic W3C trace-context propagation and `Mauve.Rpc` activities |
| [Unix sockets](08-UnixSockets/README.md) | The same request flow over a Unix-domain socket |
| [Diagnostic CLI](09-DiagnosticCli/README.md) | Drive the `Mauve.Rpc.Cli` client and server by hand |

The examples print results without contacting external services. Their
transports are raw: no encryption, authentication or authorization. The
diagnostic CLI's `/echo` target exposes complete requests, so use it only with
non-sensitive data. Examples 01-08 are built, and executed in CI by
`scripts/verify-examples.sh`.
