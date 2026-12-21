# 02 - Incremental parsing

> Source code: [examples/02-IncrementalParsing](https://github.com/mauve/Mauve.Rpc/tree/286bf604fef3a942f9183d3dd8f1fa1d73a38608/examples/02-IncrementalParsing)

Feeds one message to `MessageParser` three bytes at a time and prints receiver
events as they arrive. Use the push parsers when input arrives in arbitrary
chunks and you do not want to buffer a whole frame first.

```sh
dotnet run --project examples/02-IncrementalParsing
```

Chunks passed to receiver callbacks are borrowed only for the callback. The
parser leaves bytes after a message unconsumed, so the caller must verify the
message ends at the frame boundary. See [push parsing](../../docs/Requirements/FEAT-0003-Push-Parsing.md).
