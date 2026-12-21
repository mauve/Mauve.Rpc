# ADR-003: RPC runtime and framed socket boundaries

## Status

Accepted. The establishment wrappers are superseded by
[ADR-008](ADR-008-Session-Establishment-And-Reconnect.md); connected protocol
and transport boundaries remain unchanged.

## Context

[FEAT-0004](../Requirements/FEAT-0004-Socket-Transports.md),
[FEAT-0005](../Requirements/FEAT-0005-Rpc-Runtime.md), and
[FEAT-0006](../Requirements/FEAT-0006-Diagnostic-Cli.md) connect the existing
message codec to concurrent requests and a usable diagnostic executable.

## Decision

Keep protocol types in the protocol project and transport contracts independent
of message contents. TCP and Unix use the same uint32 little-endian length
prefix; concrete transports remain separate projects.

Buffer outbound messages before sending a length prefix. This reuses the
streaming writer and prevents validation failures from corrupting an active
connection. Received frames own arrays so returned messages remain usable
without exposing a new disposable-message API. These choices cost bounded
buffering and avoid unsafe pooling lifetimes; no performance claim is made.

Use one receive loop per connected session, serialized writes, and bounded
request-ID correlation. After establishment, peers have identical capabilities:
either may originate a request. `RpcSession` owns all request/response behavior;
`RpcClient` is a thin convenience subclass, while `RpcServer` owns listening and
session initialization. Requests use message ID zero; responses and notifications
echo that ID. A uint32 flow ID groups the request and its cancellation attempts,
which use separate uint16 message IDs. Transports preserve message order.
Outbound pending requests and inbound active requests use separate ID spaces:
both peers may concurrently send flow ID one without ambiguity.
Cancellation after sending stops waiting, not remote execution; retain the
correlation slot until the reply or disconnect to avoid late-reply confusion.
Transport cancellation explicitly distinguishes an unsent frame from a possibly
partial write, allowing only the former to release its slot without disconnecting.
Requests carry an explicit ASCII traceparent string; an empty string means
absence. Responses echo the received value. Automatic Activity propagation is
proposed separately in [ADR-004](ADR-004-Distributed-Tracing.md), not implemented.

Expose both raw CBOR and typed request overloads. The typed path uses the small
runtime-owned `IArgumentSerializer` interface. Dahomey.Cbor and generated DTO
contexts belong only to application-side adapters. This keeps
raw runtime consumers free to choose serializers and avoids reflection in
NativeAOT. Generated metadata must cover supported type graphs. The investigated
Dahomey 1.28.0 generated path produces native analysis warnings, so its example
stays JIT-only in tests; production integration is planned rather than claimed.

Use async session initialization and async per-session request callbacks.
Applications install a required error observer; invalid requests fail closed.
Handlers must honor cancellation and can send only one final response.
Receiving responses remains active during async session initialization and
request handlers. Only application request dispatch waits for initialization,
allowing initialization and handlers to await reverse requests without deadlock.
A peer without a request handler responds 501. An installed handler without an
error observer faults the session on failure instead of silently recovering.
Overload replies run outside the receive loop, with a separate bounded set of
pending writes. If that set fills, the session fails explicitly instead of
blocking bidirectional traffic or allowing unbounded buffering. Initialization
uses the session lifetime and must finish cleanup when its peer disconnects.

Do not unlink Unix paths automatically. .NET's normal bound endpoint disposal
deletes a substituted path too. A custom endpoint disables that deletion.
Callers explicitly clean up their own stale paths; a pre-existing endpoint
causes bind to fail. This favors filesystem safety over automatic restart.

## Consequences

Raw transports are not secure channels. Applications control access and
authentication. Per-session limits multiply across sessions and require
deployment-specific tuning. There are no retries or hidden timeouts.
Long-running flows support bounded notification delivery and explicit wire
cancellation. A cancellation response is optional and does not finish the flow;
the final response completes unresolved cancellation attempts with a local
cancelled outcome.
Flow IDs can be reused after a flow ends. Ordered delivery separates conforming
flows, but the wire format cannot distinguish a nonconforming late message
from an earlier flow after ID reuse. Active handler and send work remains
bounded and tracked after a final response.

The CLI's `/echo` is intentionally unsafe for sensitive messages and warns
users; ordinary errors remain redacted. Native execution must verify actual
typed serialization, not only an unused dependency's publish compatibility.
