# 01 - Message framing

> Source code: [examples/01-MessageFraming](https://github.com/mauve/Mauve.Rpc/tree/v0.1.0/examples/01-MessageFraming)

Writes one request message with `MessageWriter`, reads it back with
`MessageReader`, and shows that a truncated frame is rejected. It uses only the
protocol library and no transport.

```sh
dotnet run --project examples/01-MessageFraming
```

The reader's payloads borrow the frame memory, so keep the frame unchanged
while using the message. Choose `MessageReaderLimits` for your application;
a violation throws `FormatException`. See the
[message format](https://github.com/mauve/Mauve.Rpc/blob/v0.1.0/docs/Requirements/FEAT-0001-Message-Format.md).
