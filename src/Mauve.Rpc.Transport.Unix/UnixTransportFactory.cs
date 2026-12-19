namespace Mauve.Rpc.Transport.Unix;

public sealed class UnixTransportFactory : ITransportFactory
{
    public bool SupportsUri(Uri endpoint) => endpoint.IsAbsoluteUri && endpoint.Scheme == "unix";
    public ValueTask<ITransportConnection> ConnectAsync(Uri endpoint, int maxFrameBytes, CancellationToken cancellationToken) =>
        UnixTransport.ConnectAsync(endpoint, maxFrameBytes, cancellationToken);
    public ITransportListener Listen(Uri endpoint, int maxFrameBytes) => UnixTransport.Listen(endpoint, maxFrameBytes);
}
