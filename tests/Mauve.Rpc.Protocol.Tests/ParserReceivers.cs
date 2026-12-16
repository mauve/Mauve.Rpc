namespace Mauve.Rpc.Protocol.Tests;

internal sealed class RecordingFrameReceiver : IFrameReceiver
{
    internal List<byte> Bytes { get; } = [];
    internal Action<ReadOnlyMemory<byte>>? ChunkAction { get; init; }

    public void OnFrameChunk(ReadOnlyMemory<byte> chunk)
    {
        ChunkAction?.Invoke(chunk);
        Bytes.AddRange(chunk.ToArray());
    }
}

internal sealed class RecordingHeaderReceiver : IHeaderReceiver
{
    internal MessageHeader? Header { get; private set; }
    internal int Count { get; private set; }

    public void OnHeader(MessageHeader header)
    {
        Header = header;
        Count++;
    }
}

internal sealed class RecordingMessageReceiver : IMessageReceiver
{
    private List<byte>? current;

    internal MessageHeader? Header { get; private set; }
    internal List<string> Events { get; } = [];
    internal List<byte[]> Payloads { get; } = [];
    internal Action<ReadOnlyMemory<byte>>? ChunkAction { get; init; }

    public void OnHeader(MessageHeader header)
    {
        Header = header;
        Events.Add("header");
    }

    public void OnPayloadStart(PayloadDescriptor payload)
    {
        Events.Add($"start:{payload.Name}");
        current = [];
    }

    public void OnPayloadChunk(ReadOnlyMemory<byte> chunk)
    {
        ChunkAction?.Invoke(chunk);
        current!.AddRange(chunk.ToArray());
    }

    public void OnPayloadEnd()
    {
        Events.Add("end");
        Payloads.Add([.. current!]);
        current = null;
    }
}
