using System.Net.Sockets;
using Mauve.Rpc;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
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
    await using ITransportListener listener = UnixTransport.Listen(new Uri($"unix://{path}"));
    await using var server = new RpcServer(listener)
    {
        OnError = error => Console.Error.WriteLine($"Session failed: {error.Message}"),
        OnSessionAsync = (session, _) =>
        {
            session.OnRequestFlowAsync = (flow, cancellationToken) => flow.RespondAsync(200, [], [], cancellationToken);
            return Task.CompletedTask;
        }
    };
    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
    Task serverRun = server.RunAsync(stop.Token);

    await using (var client = new RpcClient(await UnixTransport.ConnectAsync(listener.Endpoint, cancellationToken: token)))
    {
        Message response = await client.Request("/ping", "", [], ReadOnlyMemory<byte>.Empty, [], token);
        Console.WriteLine($"Status {response.StatusCode} over {listener.Endpoint}");
    }

    await stop.CancelAsync();
    await serverRun;
}
finally
{
    // The example owns this private directory and has verified the server has shut down.
    Directory.Delete(directory, recursive: true);
}

return 0;
