using System.Net.Sockets;
using Mauve.Rpc;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport.Unix;

if (!Socket.OSSupportsUnixDomainSockets)
{
    Console.Error.WriteLine("This example requires Unix-domain socket support.");
    return 1;
}

using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
CancellationToken token = lifetime.Token;

// Use a private directory: Unix listeners never unlink endpoint paths, and shared temporary paths are risky.
string directory = Directory.CreateTempSubdirectory("mauve-rpc-example-").FullName;
string path = Path.Combine(directory, "rpc.sock");
try
{
    var factory = new RpcSessionFactory(new UnixTransportFactory())
    {
        OnError = error => Console.Error.WriteLine($"Session failed: {error.Message}"),
        ConfigureSession = session =>
        {
            session.OnRequestFlowAsync = (flow, cancellationToken) => flow.RespondAsync(200, [], [], cancellationToken);
        }
    };
    await using var server = factory.Listen(new Uri($"unix://{path}"));

    await using (var client = await factory.ConnectAsync(server.Endpoint, token))
    {
        Message response = await client.Request("/ping", "", [], ReadOnlyMemory<byte>.Empty, [], token);
        Console.WriteLine($"Status {response.StatusCode} over {server.Endpoint}");
    }

    await server.DisposeAsync();
}
finally
{
    // The example owns this private directory and has verified the server has shut down.
    Directory.Delete(directory, recursive: true);
}

return 0;
