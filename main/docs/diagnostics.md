# CLI diagnostics

The CLI owns numeric diagnostic IDs 1001 through 1007, displayed as `RPC1001`
through `RPC1007`. They are fixed, safe messages. Console output is not covered
by the Microsoft.Extensions.Logging analyzer. No payload, authorization, custom
header value, or original exception message is emitted in routine errors.

| Code | Cause and safe public message | Troubleshooting |
| --- | --- | --- |
| RPC1001 | Connection failed | Check endpoint, peer lifetime, and message limits. |
| RPC1002 | Socket operation failed | Check bind conflicts, permissions, routing, and Unix path ownership. |
| RPC1003 | Invalid peer RPC frame | Check protocol version, framing, and peer implementation. |
| RPC1004 | Unsupported transport platform | Use TCP or a platform with Unix-domain sockets. |
| RPC1005 | Request or session failed | Check handler behavior, request conventions, and capacity limits. CLI details stay redacted. |
| RPC1006 | Invalid endpoint | Use `tcp://IP:PORT/` or `unix:///absolute/path.sock`, with no credentials, query, or fragment. |
| RPC1007 | Invalid request metadata | Check ASCII target, header syntax, and message limits. |

`/echo` and explicit client payload output are diagnostic data, not routine logs.
They may contain secrets even though terminal control characters are escaped.
