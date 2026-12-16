using System.Buffers;
using System.Collections.Concurrent;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Tests;

[TestClass]
public sealed class BidirectionalTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-004")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-001")]
    public async Task BothPeersUseIdOneConcurrentlyIncludingDuringSessionInitialization()
    {
        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var inbound = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reverseResponse = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = new ConcurrentQueue<Exception>();
        var options = new RpcOptions { MaxInFlightRequests = 1 };
        var acceptingSerializer = new FixtureSerializer();
        var connectingSerializer = new FixtureSerializer();
        await using var server = new RpcServer(listener, options, acceptingSerializer)
        {
            OnError = errors.Enqueue,
            OnSessionAsync = async (session, token) =>
            {
                session.OnRequestAsync = (request, respond, cancellation) => respond(200, request.Payloads, [], cancellation);
                Message response = await session.Request("/from-acceptor", "", new byte[26], [], (byte)2, [], token);
                reverseResponse.SetResult(response);
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcClient(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token),
            options, connectingSerializer,
            onRequestAsync: async (request, respond, token) =>
            {
                inbound.SetResult(request);
                await release.Task.WaitAsync(token);
                await respond(200, request.Payloads, [], token);
            },
            onError: errors.Enqueue))
        {
            Task<Message> forward = client.Request("/from-connector", "", new byte[26], [], (byte)1, [], lifetime.Token);
            Message request = await inbound.Task.WaitAsync(lifetime.Token);
            Assert.AreEqual(1u, request.MessageId);
            Assert.IsFalse(forward.IsCompleted);
            release.SetResult();
            Message reverse = await reverseResponse.Task.WaitAsync(lifetime.Token);
            Message normal = await forward;
            Assert.AreEqual(1u, normal.MessageId);
            Assert.AreEqual(1u, reverse.MessageId);
            Assert.AreSequenceEqual(new byte[] { 1 }, normal.Payloads[0].Content.ToArray());
            Assert.AreSequenceEqual(new byte[] { 2 }, reverse.Payloads[0].Content.ToArray());
            Assert.AreEqual(1, acceptingSerializer.Calls);
            Assert.AreEqual(1, connectingSerializer.Calls);
        }

        await lifetime.CancelAsync();
        await run;
        Assert.IsEmpty(errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-004")]
    public async Task HandlersCanAwaitNestedRequestsBackAcrossTheSameConnection()
    {
        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var errors = new ConcurrentQueue<Exception>();
        await using var server = new RpcServer(listener)
        {
            OnError = errors.Enqueue,
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestAsync = async (request, respond, token) =>
                {
                    if (request.Target == "/leaf")
                    {
                        await respond(200, request.Payloads, [], token);
                        return;
                    }

                    Message callback = await Request(session, "/callback", 2, token);
                    await respond(callback.StatusCode, callback.Payloads, [], token);
                };
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcClient(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token),
            onError: errors.Enqueue))
        {
            client.OnRequestAsync = async (request, respond, token) =>
            {
                Assert.AreEqual("/callback", request.Target);
                Message leaf = await Request(client, "/leaf", 3, token);
                Assert.AreEqual(2u, leaf.MessageId);
                await respond(200, leaf.Payloads, [], token);
            };
            Message result = await Request(client, "/outer", 1, lifetime.Token);
            Assert.AreEqual((ushort)200, result.StatusCode);
            Assert.AreSequenceEqual(new byte[] { 3 }, result.Payloads[0].Content.ToArray());
        }

        await lifetime.CancelAsync();
        await run;
        Assert.IsEmpty(errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-004")]
    public async Task ASessionWithoutAnInboundHandlerReturns501WithoutLosingOutboundRequests()
    {
        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        await using ITransportConnection acceptor = await listener.AcceptAsync(lifetime.Token);
        await using var first = new RpcSession(connector);
        await using var second = new RpcSession(acceptor);
        Message[] responses = await Task.WhenAll(Request(first, "/unsupported", 1, lifetime.Token),
            Request(second, "/unsupported", 2, lifetime.Token));
        foreach (Message response in responses)
        {
            Assert.AreEqual((ushort)501, response.StatusCode);
            Assert.AreEqual(1u, response.MessageId);
        }
    }

    private static Task<Message> Request(RpcSession session, string target, byte argument, CancellationToken cancellationToken) =>
        session.Request(target, "", new byte[26], [], new ReadOnlyMemory<byte>(new byte[] { argument }), [], cancellationToken);

    private CancellationTokenSource Lifetime()
    {
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        return lifetime;
    }

    private sealed class FixtureSerializer : IArgumentSerializer
    {
        internal int Calls { get; private set; }

        public ReadOnlyMemory<byte> Serialize<T>(T value)
        {
            Calls++;
            return value is byte number ? new byte[] { number } : throw new NotSupportedException("Unsupported fixture.");
        }
    }

    public TestContext TestContext { get; set; }
}
