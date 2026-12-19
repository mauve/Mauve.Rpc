namespace Mauve.Rpc.Transport;

/// <summary>Creates owned connections and listeners for explicitly supported URI schemes.</summary>
public interface ITransportFactory
{
    bool SupportsUri(Uri endpoint);
    ValueTask<ITransportConnection> ConnectAsync(Uri endpoint, int maxFrameBytes, CancellationToken cancellationToken);
    ITransportListener Listen(Uri endpoint, int maxFrameBytes);
}

public enum TransportDisconnectReason { PeerClosed, Failure, Disposed }

public sealed record TransportDisconnect(TransportDisconnectReason Reason, Exception? Error = null);

/// <summary>Optional sticky close signal. Does not consume frames or require another reader.</summary>
public interface ITransportDisconnectSource
{
    Task<TransportDisconnect> Disconnected { get; }
}
