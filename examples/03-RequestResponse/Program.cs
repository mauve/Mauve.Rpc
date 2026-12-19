using System.Buffers;
using System.Text;
using Mauve.Rpc;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport.Tcp;

using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
CancellationToken token = lifetime.Token;

// Port zero asks the operating system for a free loopback port.
var factory = new RpcSessionFactory(new TcpTransportFactory())
{
    OnError = error => Console.Error.WriteLine($"Session failed: {error.Message}"),
    ConfigureSession = session =>
    {
        session.OnRequestFlowAsync = (flow, cancellationToken) => flow.Request.Target switch
        {
            "/hello" => flow.RespondAsync(200, TextPayloads("hello"), [], cancellationToken),
            _ => flow.RespondAsync(404, [], [], cancellationToken)
        };
    }
};
await using var server = factory.Listen(new Uri("tcp://127.0.0.1:0/"));
Console.WriteLine($"Listening on {server.Endpoint}");

await using (var client = await factory.ConnectAsync(server.Endpoint, token))
{
    foreach (string target in new[] { "/hello", "/missing" })
    {
        Message response = await client.Request(target, authorization: "", headers: [],
            arguments: ReadOnlyMemory<byte>.Empty, otherPayloads: [], cancellationToken: token);
        string body = response.Payloads.Count > 1 ? Encoding.UTF8.GetString(response.Payloads[1].Content) : "";
        Console.WriteLine($"{target} -> {response.StatusCode} {body}".TrimEnd());
    }
}

await server.DisposeAsync();

// The first payload is always the (here empty) CBOR arguments; further payloads follow it.
static List<Payload> TextPayloads(string text) =>
[
    new("arguments", "cbor", ReadOnlySequence<byte>.Empty),
    new("body", "text/plain", new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(text)))
];
