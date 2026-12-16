using System.Net;
using System.Net.Sockets;

namespace Mauve.Rpc.Transport.Tcp;

/// <summary>Raw TCP transport, without encryption or authentication.</summary>
public static class TcpTransport
{
    public static async ValueTask<ITransportConnection> ConnectAsync(Uri url,
        int maxFrameBytes = 16 * 1024 * 1024, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFrameBytes);
        IPEndPoint endpoint = TransportEndpoints.Tcp(url, listening: false);
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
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
        IPEndPoint endpoint = TransportEndpoints.Tcp(url, listening: true);
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(endpoint);
            socket.Listen(128);
            return new Listener(socket, maxFrameBytes);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private sealed class Listener(Socket socket, int maxFrameBytes) : ITransportListener
    {
        public Uri Endpoint { get; } = new($"tcp://{socket.LocalEndPoint}/");

        public async ValueTask<ITransportConnection> AcceptAsync(CancellationToken cancellationToken)
        {
            Socket accepted = await socket.AcceptAsync(cancellationToken).ConfigureAwait(false);
            accepted.NoDelay = true;
            return new StreamTransportConnection(new NetworkStream(accepted, ownsSocket: true), maxFrameBytes);
        }

        public ValueTask DisposeAsync()
        {
            socket.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
