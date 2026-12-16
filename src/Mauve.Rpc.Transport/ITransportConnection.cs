namespace Mauve.Rpc.Transport;

/// <summary>A duplex framed connection with one reader and serialized writers.</summary>
public interface ITransportConnection : IAsyncDisposable
{
    /// <summary>Reads an owned, stable frame, or null for clean EOF between frames.</summary>
    ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>Sends one frame. Keep its memory unchanged until completion.</summary>
    ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken);
}

/// <summary>A listener that transfers ownership of each accepted connection to its caller.</summary>
public interface ITransportListener : IAsyncDisposable
{
    /// <summary>Gets the actual listening endpoint, including an assigned ephemeral port.</summary>
    Uri Endpoint { get; }

    /// <summary>Accepts a connection, or throws on cancellation or listener failure.</summary>
    ValueTask<ITransportConnection> AcceptAsync(CancellationToken cancellationToken);
}
