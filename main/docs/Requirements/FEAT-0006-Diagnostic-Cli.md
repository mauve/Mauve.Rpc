# FEAT-0006: Diagnostic CLI

## Status

**PARTIAL** - native generated-Dahomey integration remains
[planned](Planned/FEAT-0006-Diagnostic-Cli.md).

## Capability

The CLI acts as a simple RPC server or a single-request client over TCP and Unix
sockets.

## Context

Commands use Mauve.Cli's declarative API. The CLI may depend on Dahomey.Cbor;
the runtime may not. See
[ADR-003](../Architecture/ADR-003-Rpc-Runtime-And-Transports.md).

## Requirements

### FEAT-0006-001 - Commands and targets

The CLI MUST accept `server <url>` and `client <url> <target> [payload]`.
The server MUST return 500 for `/error`, 200 with `hello` for `/hello`, and
404 for unknown targets. The optional client payload MUST be UTF-8 `text/plain`
named `body` in position two after empty arguments. An explicitly empty payload
MUST remain distinct from an absent payload. Client output MUST identify status
and payloads. Non-2xx and local failures MUST return a nonzero exit code.

**Security:** Raw sockets do not provide authentication. Terminal output MUST
escape untrusted control characters. Errors MUST use safe messages.

**Acceptance:** Real-process checks cover both transports, every target,
optional Unicode and empty text, invalid endpoints, and exit codes.

### FEAT-0006-002 - Complete diagnostic echo

`/echo` MUST return 200 and a text description of every parsed message field and
every payload's name, content type, length, and complete bytes. Binary bytes MUST
use a lossless encoding. If the description exceeds response limits, the server
MUST return 413 rather than a truncated success.

**Security:** Echo deliberately exposes authorization, headers, and payloads.
Server startup and help MUST warn against sensitive input. Routine diagnostics
MUST NOT include these values.

**Acceptance:** Tests decode the description and compare fields and binary data,
including oversized-response rejection.

### FEAT-0006-003 - Serializer boundary and native execution

The CLI commands and serializer-neutral typed request path MUST work in a
NativeAOT executable.
Ctrl+C MUST initiate cancellation and clean process termination.

**Security:** The runtime and production CLI MUST remain independent of
serializer implementation packages that do not pass their native build.

**Acceptance:** A native smoke host exercises typed serializer injection and real
CLI exchanges. The JIT-only Dahomey example is not evidence of native support.

## Design

The normal client command omits typed arguments; it does not invent an extra
DTO or CLI argument. A JIT-only Dahomey adapter example under the CLI tests
verifies generated records and nested collections against an independent CBOR
reader. Dahomey 1.28.0 generated contexts still produce trimming/AOT warnings;
the example and its dependency are excluded from production projects and the
native host. No warnings are suppressed. Null arguments use the protocol's
empty placeholder, not an encoded CBOR null.

Diagnostics use the `RPC1001` through `RPC1007` namespace documented in the
[catalog](../diagnostics.md). These are safe CLI diagnostics, not a claim that
the logging analyzer validates Console output. No automatic retries occur.
The application's error boundary maps expected failures through Mauve.Cli.

## Metrics Impact

**Instruments:** none - this diagnostic executable reports status directly.

**Emission points:** none.

**Tags:** none.

**Privacy:** Full message data is confined to explicitly requested echo and
client output; routine errors use fixed safe messages.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

See [CLI tests](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Cli.Tests/CliTests.cs), the
[native smoke host](https://github.com/mauve/Mauve.Rpc/blob/286bf604fef3a942f9183d3dd8f1fa1d73a38608/tests/Mauve.Rpc.Smoke/Program.cs), and the
[validation ledger](../validation-gaps.md). A native publish alone is not
execution evidence.

## Diagrams

```text
CLI client -> TCP or Unix -> RpcSession -> /hello, /error, /echo
JIT-only example -> generated Dahomey metadata -> serializer-neutral interface
```
