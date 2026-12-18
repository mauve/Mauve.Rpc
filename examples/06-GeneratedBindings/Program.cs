using Mauve.Rpc;
using Mauve.Rpc.Bindings;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;

using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
CancellationToken token = lifetime.Token;

await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: token);
ITransportConnection acceptor = await listener.AcceptAsync(token);
await using var provider = new RpcSession(acceptor, onError: error => Console.Error.WriteLine(error.Message));
await using var consumer = new RpcSession(connector, onError: error => Console.Error.WriteLine(error.Message));

// Expose an implementation on one peer; query it, with schema negotiation, from the other.
provider.BindInterface<ITools>(new Tools());
ITools tools = await consumer.QueryInterfaceAsync<ITools>(token);

Console.WriteLine($"Sum: {await tools.AddAsync(40, 2, token)}");
Toolbox echoed = await tools.EchoAsync(new Toolbox { Name = "hammer", Sizes = [1, 2, 3] }, token);
Console.WriteLine($"Echo: {echoed.Name} [{string.Join(", ", echoed.Sizes)}]");

// A typed long-running call: read progress while awaiting the result.
await using RpcCall<string, int> call = await tools.BuildAsync("release", token);
await foreach (int percent in call.Progress.WithCancellation(token))
{
    Console.WriteLine($"Progress: {percent}%");
}

Console.WriteLine($"Artifact: {await call.Completion.WaitAsync(token)}");

try
{
    _ = await tools.FailAsync(token);
}
catch (RpcRemoteException error)
{
    Console.WriteLine($"Remote error status: {error.StatusCode}");
}

[RpcDataContract]
public sealed class Toolbox
{
    [RpcMember(1)]
    public string Name { get; set; } = "";

    [RpcMember(2)]
    public List<int> Sizes { get; set; } = [];
}

[RpcInterface("example.tools", version: 1)]
public interface ITools
{
    Task<int> AddAsync(int a, int b, CancellationToken cancellationToken);

    Task<Toolbox> EchoAsync(Toolbox value, CancellationToken cancellationToken);

    Task<RpcCall<string, int>> BuildAsync(string name, CancellationToken cancellationToken);

    Task<int> FailAsync(CancellationToken cancellationToken);
}

public sealed class Tools : ITools
{
    public Task<int> AddAsync(int a, int b, CancellationToken cancellationToken) => Task.FromResult(a + b);

    public Task<Toolbox> EchoAsync(Toolbox value, CancellationToken cancellationToken) => Task.FromResult(value);

    public Task<RpcCall<string, int>> BuildAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(RpcCall.Run<string, int>(async context =>
        {
            await context.ReportAsync(10);
            await context.ReportAsync(100);
            return name + ".zip";
        }));
    }

    public Task<int> FailAsync(CancellationToken cancellationToken) =>
        Task.FromException<int>(new InvalidOperationException("The example implementation always fails."));
}
