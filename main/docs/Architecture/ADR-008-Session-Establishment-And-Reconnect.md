# ADR-008: Session establishment and reconnect

## Status

Accepted. Extends [ADR-003](ADR-003-Rpc-Runtime-And-Transports.md).

## Context

`RpcClient` was a convenience session subclass. `RpcServer` owned many sessions,
so a single `RpcSession.Listen` would conflate two lifetimes. Reconnect also
changes peer and correlation state, even when the application wants a stable
object. [FEAT-0005-008/009](../Requirements/FEAT-0005-Rpc-Runtime.md) own the
behavior; [FEAT-0004-004](../Requirements/FEAT-0004-Socket-Transports.md) owns
provider registration and optional close observation.

## Decision

Use an explicitly configured session factory, an owning listener, and a stable
bidirectional session. Each physical connection owns the existing protocol
engine. Retry never resumes or replays flows. Accepted and directly supplied
connections are one-shot; URI and reusable connector sessions may reconnect.

Factory defaults are applied before traffic. Per-connection initialization
runs again after reconnect, allowing local bindings to be rebuilt without
configuring upcoming middleware separately for every session. Middleware
implementation remains [planned](../Requirements/Planned/FEAT-0009-Rpc-Middleware.md).

Disposal from the session's active initializer stops its connection without
joining that same callback. Session completion and external disposal still wait
for initialization cleanup. The callback scope expires when initialization
returns, so detached work cannot keep the early-return behavior.

Generated proxies capture a connection-bound view. Exports and flow callbacks
also retain that connection, not the newest engine. Old references fail locally
after disconnect, even if targets or flow IDs repeat. Applications must query
fresh interfaces after reconnect. The listener does not identify a newly
accepted connection as a continuation of a previous peer.

## Consequences

This is a source and binary breaking change: remove `RpcClient` and `RpcServer`,
replace construction with `RpcSessionFactory.ConnectAsync` and `Listen`, and
observe listener completion or dispose it to stop admission. Regenerate binding
consumers to obtain connection-bound proxy code. Direct `RpcSession` construction
still auto-starts; factory `CreateSession` permits explicit `Start`.

Retry is disabled by default. The default opt-in policy has five retries,
250 ms initial delay, a 10 s cap, jitter between half and full capped delay,
and a budget reset after 30 s continuously Ready. The Ready interval ends at
physical disconnect, excluding handler and notification cleanup time.
`TimeProvider` makes delays testable. Errors are classified at transport operations rather than treating
every application `IOException` as a transient transport failure.

Per-connection state adds bounded lifecycle allocations, but does not introduce
extra payload copies or reflection-based provider lookup. Cleanup must finish
before another attempt; cancellation-ignoring application handlers can delay it.
Initial writes belong to their flow's delivery lifetime and use the connection
cancellation token as well as caller cancellation. Concurrent transport disposal
callers await one cleanup outcome, even when the close signal is published early.
