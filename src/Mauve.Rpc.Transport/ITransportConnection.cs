namespace Mauve.Rpc.Transport;

/// <summary>A reliable, ordered duplex framed connection with one reader and serialized writers.</summary>
/// <remarks>
/// Received frames are not duplicated and preserve the order of serialized sends.
/// A successful send does not acknowledge remote application receipt.
/// </remarks>
public interface ITransportConnection : IAsyncDisposable
{
    /// <summary>Reads an owned, stable frame, or null for clean EOF between frames.</summary>
    ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>Sends one frame. Keep its memory unchanged until completion.</summary>
    /// <remarks>
    /// Throw <see cref="TransportSendCanceledException"/> only when cancellation prevented any
    /// part of the frame from being written. Other failures may have corrupted the connection.
    /// </remarks>
    ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken);
}

/// <summary>Indicates a frame was canceled before any bytes were written.</summary>
public sealed class TransportSendCanceledException : OperationCanceledException
{
    public TransportSendCanceledException(OperationCanceledException innerException, CancellationToken cancellationToken)
        : base("The frame was canceled before transmission began.", innerException, cancellationToken)
    {
    }
}

/// <summary>A listener that transfers ownership of each accepted connection to its caller.</summary>
public interface ITransportListener : IAsyncDisposable
{
    /// <summary>Gets the actual listening endpoint, including an assigned ephemeral port.</summary>
    Uri Endpoint { get; }

    /// <summary>Accepts a connection, or throws on cancellation or listener failure.</summary>
    ValueTask<ITransportConnection> AcceptAsync(CancellationToken cancellationToken);
}
