using System.Net;
using System.Net.Sockets;

namespace Mauve.Rpc.Transport.Unix;

/// <summary>Raw Unix-domain sockets; filesystem permissions control access.</summary>
/// <remarks>
/// Never unlinks a path, including on disposal. The caller must remove its own stale socket
/// after shutdown. This avoids deleting an unrelated file substituted at the endpoint path.
/// </remarks>
public static class UnixTransport
{
    public static async ValueTask<ITransportConnection> ConnectAsync(Uri url,
        int maxFrameBytes = 16 * 1024 * 1024, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFrameBytes);
        var endpoint = Endpoint(url);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        bool succeeded = false;
        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            var connection = new StreamTransportConnection(new NetworkStream(socket, ownsSocket: true), maxFrameBytes);
            succeeded = true;
            return connection;
        }
        finally
        {
            if (!succeeded)
            {
                socket.Dispose();
            }
        }
    }

    public static ITransportListener Listen(Uri url, int maxFrameBytes = 16 * 1024 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFrameBytes);
        var endpoint = Endpoint(url);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Bind(new CallerOwnedEndPoint(endpoint));
            socket.Listen(128);
            return new Listener(socket, url, maxFrameBytes);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    // Socket's automatic UnixDomainSocketEndPoint cleanup unlinks replacement files too.
    private sealed class CallerOwnedEndPoint(UnixDomainSocketEndPoint endpoint) : EndPoint
    {
        public override AddressFamily AddressFamily => AddressFamily.Unix;
        public override SocketAddress Serialize() => endpoint.Serialize();
        public override EndPoint Create(SocketAddress socketAddress) => new CallerOwnedEndPoint(
            (UnixDomainSocketEndPoint)endpoint.Create(socketAddress));
    }

    private static UnixDomainSocketEndPoint Endpoint(Uri url)
    {
        string path = TransportEndpoints.Unix(url);
        if (!Socket.OSSupportsUnixDomainSockets)
        {
            throw new PlatformNotSupportedException("Unix-domain sockets are not supported on this platform.");
        }

        return new UnixDomainSocketEndPoint(path);
    }

    private sealed class Listener(Socket socket, Uri endpoint, int maxFrameBytes) : ITransportListener
    {
        public Uri Endpoint => endpoint;

        public async ValueTask<ITransportConnection> AcceptAsync(CancellationToken cancellationToken)
        {
            Socket accepted = await socket.AcceptAsync(cancellationToken).ConfigureAwait(false);
            return new StreamTransportConnection(new NetworkStream(accepted, ownsSocket: true), maxFrameBytes);
        }

        public ValueTask DisposeAsync()
        {
            socket.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
