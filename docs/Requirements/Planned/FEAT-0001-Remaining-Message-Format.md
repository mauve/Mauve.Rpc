# FEAT-0001: Message writing

## Status

**PLANNED**

The reader is specified in the [active feature](../FEAT-0001-Message-Format.md).
The writer is not implemented.

## Capability

Serialize the binary version 1 message format.

## Context

The writer will produce frames consumed by the message reader.

## Requirements

### FEAT-0001-019 - Writer envelope

A writer MUST serialize a frame that satisfies
[FEAT-0001-012 through FEAT-0001-018](../FEAT-0001-Message-Format.md#requirements).

**Security:** Correct boundaries and validation prevent ambiguous messages.

**Acceptance:** Planned tests cover all fields, invalid input, limits, and
round trips with the reader.

## Metrics Impact

**Instruments:** none - serialization has no specified runtime metrics.

**Emission points:** none.

**Tags:** none.

**Privacy:** Headers and payloads may contain sensitive data.

**Dashboards:** none.

**Tests:** none for metrics.

## Verification

Tests and run evidence are planned, not observed.

## Diagrams

The envelope diagrams are in the active message format feature.
