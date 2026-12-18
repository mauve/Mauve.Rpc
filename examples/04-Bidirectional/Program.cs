using System.Buffers;
using System.Text;
using Mauve.Rpc;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;

using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
CancellationToken token = lifetime.Token;

await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: token);
ITransportConnection acceptor = await listener.AcceptAsync(token);

// After connection, neither side is "the server": both install a handler and both send requests.
await using var first = new RpcSession(connector, onRequestFlowAsync: (flow, cancellationToken) =>
    flow.RespondAsync(200, Text("first answers " + flow.Request.Target), [], cancellationToken));
await using var second = new RpcSession(acceptor, onRequestFlowAsync: (flow, cancellationToken) =>
    flow.RespondAsync(200, Text("second answers " + flow.Request.Target), [], cancellationToken));

// Both requests use the first outbound flow ID of their own peer, and the ID spaces are independent.
Message toSecond = await first.Request("/from-first", "", [], default, [], token);
Message toFirst = await second.Request("/from-second", "", [], default, [], token);
Console.WriteLine($"first asked: {Read(toSecond)} (flow {toSecond.FlowId})");
Console.WriteLine($"second asked: {Read(toFirst)} (flow {toFirst.FlowId})");

static List<Payload> Text(string text) =>
[
    new("arguments", "cbor", ReadOnlySequence<byte>.Empty),
    new("body", "text/plain", new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(text)))
];

static string Read(Message message) => Encoding.UTF8.GetString(message.Payloads[1].Content);
