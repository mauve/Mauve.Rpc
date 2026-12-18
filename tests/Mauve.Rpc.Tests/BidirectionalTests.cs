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
                session.OnRequestFlowAsync = (flow, cancellation) =>
                    flow.RespondAsync(200, flow.Request.Payloads, [], cancellation);
                Message response = await session.Request("/from-acceptor", "", new byte[26], [], (byte)2, [], token);
                reverseResponse.SetResult(response);
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcClient(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token),
            options, connectingSerializer,
            onRequestFlowAsync: async (flow, token) =>
            {
                inbound.SetResult(flow.Request);
                await release.Task.WaitAsync(token);
                await flow.RespondAsync(200, flow.Request.Payloads, [], token);
            },
            onError: errors.Enqueue))
        {
            Task<Message> forward = client.Request("/from-connector", "", new byte[26], [], (byte)1, [], lifetime.Token);
            Message request = await inbound.Task.WaitAsync(lifetime.Token);
            Assert.AreEqual(1u, request.FlowId);
            Assert.IsFalse(forward.IsCompleted);
            release.SetResult();
            Message reverse = await reverseResponse.Task.WaitAsync(lifetime.Token);
            Message normal = await forward;
            Assert.AreEqual(1u, normal.FlowId);
            Assert.AreEqual(1u, reverse.FlowId);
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
                session.OnRequestFlowAsync = async (flow, token) =>
                {
                    Message request = flow.Request;
                    if (request.Target == "/leaf")
                    {
                        await flow.RespondAsync(200, request.Payloads, [], token);
                        return;
                    }

                    Message callback = await Request(session, "/callback", 2, token);
                    await flow.RespondAsync(callback.StatusCode, callback.Payloads, [], token);
                };
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcClient(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token),
            onError: errors.Enqueue))
        {
            client.OnRequestFlowAsync = async (flow, token) =>
            {
                Message request = flow.Request;
                Assert.AreEqual("/callback", request.Target);
                Message leaf = await Request(client, "/leaf", 3, token);
                Assert.AreEqual(2u, leaf.FlowId);
                await flow.RespondAsync(200, leaf.Payloads, [], token);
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
            Assert.AreEqual(1u, response.FlowId);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-004")]
    public async Task SimultaneousOverloadWritesDoNotBlockResponsesInEitherDirection()
    {
        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        ITransportConnection acceptor = await listener.AcceptAsync(lifetime.Token);
        var firstTransport = new BlockOverloadTransport(connector);
        var secondTransport = new BlockOverloadTransport(acceptor);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new RpcOptions { MaxInFlightRequests = 1 };
        await using var first = new RpcSession(firstTransport, options, onRequestFlowAsync: async (_, token) =>
        {
            firstEntered.SetResult();
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
        });
        await using var second = new RpcSession(secondTransport, options, onRequestFlowAsync: async (_, token) =>
        {
            secondEntered.SetResult();
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
        });

        Task<Message> firstRequest = Request(first, "/first", 1, lifetime.Token);
        Task<Message> secondRequest = Request(second, "/second", 2, lifetime.Token);
        await Task.WhenAll(firstEntered.Task, secondEntered.Task).WaitAsync(lifetime.Token);
        await Task.WhenAll(SendFrameAsync(connector, MessageType.Request, 100, lifetime.Token),
            SendFrameAsync(acceptor, MessageType.Request, 100, lifetime.Token));
        await Task.WhenAll(firstTransport.Blocked.Task, secondTransport.Blocked.Task).WaitAsync(lifetime.Token);
        await Task.WhenAll(SendFrameAsync(connector, MessageType.Response, 1, lifetime.Token),
            SendFrameAsync(acceptor, MessageType.Response, 1, lifetime.Token));
        Message[] responses = await Task.WhenAll(firstRequest, secondRequest).WaitAsync(lifetime.Token);
        Assert.IsTrue(responses.All(response => response.StatusCode == 200));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-004")]
    public async Task OverloadWriteQueueIsBoundedAndExhaustionFaultsSession()
    {
        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection peer = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        var transport = new BlockOverloadTransport(await listener.AcceptAsync(lifetime.Token));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new RpcSession(transport, new RpcOptions { MaxInFlightRequests = 1 },
            onRequestFlowAsync: async (_, token) =>
            {
                entered.SetResult();
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
            });
        await SendFrameAsync(peer, MessageType.Request, 1, lifetime.Token);
        await entered.Task.WaitAsync(lifetime.Token);
        await SendFrameAsync(peer, MessageType.Request, 2, lifetime.Token);
        await transport.Blocked.Task.WaitAsync(lifetime.Token);
        await SendFrameAsync(peer, MessageType.Request, 3, lifetime.Token);
        IOException error = await Assert.ThrowsExactlyAsync<IOException>(() => session.Completion.WaitAsync(lifetime.Token));
        Assert.Contains("overload response limit", error.Message);
        await Assert.ThrowsExactlyAsync<IOException>(async () => await session.DisposeAsync());
    }

    private static async Task SendFrameAsync(ITransportConnection connection, MessageType type, uint id, CancellationToken token)
    {
        using var output = new MemoryStream();
        var writer = new MessageWriter(output, new RpcOptions().MessageLimits);
        await writer.WriteHeaderAsync(new(type, id, 0,
            type == MessageType.Request ? (ushort)0 : (ushort)200, new byte[26], "/test", "", [], []), token);
        writer.Complete();
        await connection.SendAsync(output.ToArray(), token);
    }

    private sealed class BlockOverloadTransport(ITransportConnection inner) : ITransportConnection
    {
        private readonly SemaphoreSlim writeGate = new(1, 1);
        internal TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken) => inner.ReceiveAsync(cancellationToken);

        public async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            await writeGate.WaitAsync(cancellationToken);
            try
            {
                Message message = new MessageReader(new RpcOptions().MessageLimits).Read(frame);
                if (message.MessageType == MessageType.Response && message.StatusCode == 503)
                {
                    Blocked.SetResult();
                    await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
                }

                await inner.SendAsync(frame, cancellationToken);
            }
            finally
            {
                writeGate.Release();
            }
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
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
