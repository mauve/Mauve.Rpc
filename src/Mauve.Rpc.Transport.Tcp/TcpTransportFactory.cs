namespace Mauve.Rpc.Transport.Tcp;

public sealed class TcpTransportFactory : ITransportFactory
{
    public bool SupportsUri(Uri endpoint) => endpoint.IsAbsoluteUri && endpoint.Scheme == "tcp";
    public ValueTask<ITransportConnection> ConnectAsync(Uri endpoint, int maxFrameBytes, CancellationToken cancellationToken) =>
        TcpTransport.ConnectAsync(endpoint, maxFrameBytes, cancellationToken);
    public ITransportListener Listen(Uri endpoint, int maxFrameBytes) => TcpTransport.Listen(endpoint, maxFrameBytes);
}
