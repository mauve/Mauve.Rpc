using System.Diagnostics;
using Mauve.Rpc;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;

using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
CancellationToken token = lifetime.Token;

// The runtime creates no exporter; the application subscribes to the "Mauve.Rpc" ActivitySource.
using var listenerOptions = new ActivityListener
{
    ShouldListenTo = source => source.Name == "Mauve.Rpc",
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    ActivityStopped = activity =>
        Console.WriteLine($"{activity.Kind} activity {activity.OperationName}: trace {activity.TraceId}, parent {activity.ParentSpanId}")
};
ActivitySource.AddActivityListener(listenerOptions);

using Activity ambient = new Activity("example-parent").SetIdFormat(ActivityIdFormat.W3C).Start();
Console.WriteLine($"Ambient trace {ambient.TraceId}, span {ambient.SpanId}");

await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: token);
ITransportConnection acceptor = await listener.AcceptAsync(token);
await using var server = new RpcSession(acceptor, onRequestFlowAsync: (flow, cancellationToken) =>
{
    Console.WriteLine($"Handler received traceparent {flow.Request.TraceParent}");
    return flow.RespondAsync(200, [], [], cancellationToken);
});
await using var client = new RpcSession(connector);

// This overload omits the traceparent argument and propagates the current usable Activity context.
Message response = await client.Request("/traced", "", [], ReadOnlyMemory<byte>.Empty, [], token);
Console.WriteLine($"Response status {response.StatusCode}, echoed traceparent {response.TraceParent}");
