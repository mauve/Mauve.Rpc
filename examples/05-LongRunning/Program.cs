using Mauve.Rpc;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport.Tcp;

using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
CancellationToken token = lifetime.Token;

var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var factory = new RpcSessionFactory(new TcpTransportFactory())
{
    OnError = error => Console.Error.WriteLine($"Session failed: {error.Message}"),
    ConfigureSession = session =>
    {
        // The handler sends notifications, waits for cancellation and then sends the final response.
        session.OnRequestFlowAsync = async (flow, cancellationToken) =>
        {
            await flow.NotifyAsync(0, [], [], cancellationToken);
            await cancelled.Task.WaitAsync(cancellationToken);
            await flow.NotifyAsync(0, [], [], cancellationToken);
            await flow.RespondAsync(200, [], [], cancellationToken);
        };
        session.OnCancelAsync = async (_, _, respond, cancellationToken) =>
        {
            await respond(201, [], [], cancellationToken);
            cancelled.TrySetResult();
        };
    }
};
await using var server = factory.Listen(new Uri("tcp://127.0.0.1:0/"));

await using (var client = await factory.ConnectAsync(server.Endpoint, token))
{
    int notifications = 0;
    RpcRequestFlow flow = await client.StartRequestAsync("/work", "", "", [], default, [],
        (_, _) =>
        {
            Console.WriteLine($"Notification {Interlocked.Increment(ref notifications)}");
            return Task.CompletedTask;
        },
        cancellationToken: token);

    // A cancel message has its own ID and does not end the flow.
    RpcCancelResult cancel = await flow.CancelAsync(default, [], token);
    Console.WriteLine($"Cancel response: {cancel.Response?.StatusCode}");
    Message final = await flow.Response.WaitAsync(token);
    Console.WriteLine($"Final status: {final.StatusCode}, notifications: {notifications}");
}

await server.DisposeAsync();
