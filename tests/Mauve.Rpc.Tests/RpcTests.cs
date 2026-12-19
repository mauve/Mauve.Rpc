using System.Buffers;
using System.Collections.Concurrent;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Tests;

[TestClass]
public sealed class RpcTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-001")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-002")]
    public async Task ConcurrentRequestsCorrelateOutOfOrderAndRetainOwnedPayloads()
    {
        using var lifetime = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using var server = new RpcSessionListener(listener);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = new ConcurrentQueue<Exception>();
        server.OnError = errors.Enqueue;
        server.OnSessionAsync = (session, _) =>
        {
            session.OnRequestFlowAsync = async (flow, token) =>
            {
                Message request = flow.Request;
                if (request.Target == "/first")
                {
                    firstStarted.SetResult();
                    await releaseFirst.Task.WaitAsync(token);
                }

                await flow.RespondAsync(200, request.Payloads, [], token);
            };
            return Task.CompletedTask;
        };
        Task run = server.RunAsync(lifetime.Token);
        Message retained;
        await using (var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token)))
        {
            Task<Message> first = Request(client, "/first", new byte[] { 1 }, lifetime.Token);
            await firstStarted.Task.WaitAsync(lifetime.Token);
            retained = await Request(client, "/second", new byte[] { 2 }, lifetime.Token);
            Assert.IsFalse(first.IsCompleted);
            releaseFirst.SetResult();
            Message response = await first;
            Assert.AreNotEqual(response.FlowId, retained.FlowId);
            Assert.AreEqual((ushort)0, response.MessageId);
            Assert.AreSequenceEqual(new byte[] { 1 }, response.Payloads[0].Content.ToArray());
            Assert.AreSequenceEqual(new byte[] { 2 }, retained.Payloads[0].Content.ToArray());
        }

        Assert.AreSequenceEqual(new byte[] { 2 }, retained.Payloads[0].Content.ToArray());
        await lifetime.CancelAsync();
        await run;
        Assert.IsEmpty(errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-001")]
    public async Task RawAndGenericArgumentsSharePayloadOrderingWithoutConcreteSerializerDependency()
    {
        using var lifetime = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using var server = EchoServer(listener);
        Task run = server.RunAsync(lifetime.Token);
        var serializer = new IntegerSerializer();
        await using (var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token), serializer: serializer))
        {
            Message typed = await client.Request("/x", "auth", "", [new("X-Example", "value")],
                7, [new("body", "text/plain", new ReadOnlySequence<byte>(new byte[] { 65 }))], lifetime.Token);
            Assert.AreEqual(1, serializer.Calls);
            Assert.AreSequenceEqual(new byte[] { 7 }, typed.Payloads[0].Content.ToArray());
            Assert.AreEqual("body", typed.Payloads[1].Name);
            Assert.AreSequenceEqual(new byte[] { 65 }, typed.Payloads[1].Content.ToArray());
            Assert.AreEqual("", typed.Authorization);
            Message raw = await Request(client, "/x", new byte[] { 8 }, lifetime.Token);
            Assert.AreSequenceEqual(new byte[] { 8 }, raw.Payloads[0].Content.ToArray());
            Assert.AreEqual(1, serializer.Calls);
            Message omitted = await client.Request<string>("/x", "", "", [], null, [], lifetime.Token);
            Assert.AreEqual(0L, omitted.Payloads[0].Content.Length);
            Assert.AreEqual(1, serializer.Calls);
        }

        await lifetime.CancelAsync();
        await run;
        string deps = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Mauve.Rpc.Tests.deps.json"), TestContext.CancellationToken);
        Assert.DoesNotContain("Dahomey", deps);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-001")]
    public async Task MissingSerializerAndInvalidMetadataSendNothingAndLeaveConnectionUsable()
    {
        using var lifetime = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using var server = EchoServer(listener);
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token)))
        {
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                client.Request("/x", "", "", [], 42, [], lifetime.Token));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                client.Request("", "", "", [], ReadOnlyMemory<byte>.Empty, [], lifetime.Token));
            Message good = await Request(client, "/x", ReadOnlyMemory<byte>.Empty, lifetime.Token);
            Assert.AreEqual((ushort)200, good.StatusCode);
        }

        await lifetime.CancelAsync();
        await run;
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task CanceledRequestKeepsItsSlotUntilLateReplyThenCapacityIsRestored()
    {
        using var lifetime = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSessionListener(listener)
        {
            OnError = error => Assert.Fail(error.Message),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = async (flow, token) =>
                {
                    Message request = flow.Request;
                    if (request.Target == "/wait")
                    {
                        arrived.SetResult();
                        await release.Task.WaitAsync(token);
                    }

                    await flow.RespondAsync(200, [], [], token);
                };
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token),
            new RpcOptions { MaxInFlightRequests = 1 }))
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            Task<Message> request = Request(client, "/wait", default, cancel.Token);
            await arrived.Task.WaitAsync(lifetime.Token);
            await cancel.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => request);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Request(client, "/capacity", default, lifetime.Token));
            release.SetResult();
            // A second socket exchange is not a timing proxy: wait for the late response to be consumed.
            while (true)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                try
                {
                    Message response = await Request(client, "/after", default, lifetime.Token);
                    Assert.AreEqual((ushort)200, response.StatusCode);
                    break;
                }
                catch (InvalidOperationException)
                {
                    await Task.Yield();
                }
            }
        }

        await lifetime.CancelAsync();
        await run;
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-002")]
    public async Task HandlerFailureMissingReplyAndInvalidReplyReturnSafe500AndAreReported()
    {
        using var lifetime = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var errors = new ConcurrentQueue<Exception>();
        await using var server = new RpcSessionListener(listener)
        {
            OnError = errors.Enqueue,
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = (flow, token) =>
                {
                    Message request = flow.Request;
                    return request.Target switch
                    {
                        "/throw" => throw new InvalidOperationException("private"),
                        "/missing" => Task.CompletedTask,
                        "/invalid" => flow.RespondAsync(200, [new("bad", "", ReadOnlySequence<byte>.Empty)], [], token),
                        _ => flow.RespondAsync(500, [], [], token)
                    };
                };
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token)))
        {
            foreach (string target in new[] { "/throw", "/missing", "/invalid" })
            {
                Message response = await Request(client, target, default, lifetime.Token);
                Assert.AreEqual((ushort)500, response.StatusCode);
                Assert.IsEmpty(response.Payloads);
            }
        }

        await lifetime.CancelAsync();
        await run;
        Assert.HasCount(3, errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task DisconnectFailsPendingRequestsAndServerShutdownCancelsHandlers()
    {
        using var lifetime = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSessionListener(listener)
        {
            OnError = error => Assert.Fail(error.Message),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = async (_, token) =>
                {
                    entered.SetResult();
                    await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
                };
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token));
        Task<Message> request = Request(client, "/wait", default, lifetime.Token);
        await entered.Task.WaitAsync(lifetime.Token);
        await server.DisposeAsync();
        await Assert.ThrowsAsync<IOException>(() => request);
        await Assert.ThrowsAsync<IOException>(() => client.Completion);
        await Assert.ThrowsAsync<IOException>(async () => await client.DisposeAsync());
        await run;
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-002")]
    public async Task SecondResponseIsReportedWithoutSendingAnotherFrame()
    {
        using var lifetime = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSessionListener(listener)
        {
            OnError = error => reported.TrySetResult(error),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = async (flow, token) =>
                {
                    Message request = flow.Request;
                    await flow.RespondAsync(200, [], [], token);
                    if (request.Target == "/twice")
                    {
                        await flow.RespondAsync(201, [], [], token);
                    }
                };
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token)))
        {
            Assert.AreEqual((ushort)200, (await Request(client, "/twice", default, lifetime.Token)).StatusCode);
            Assert.IsInstanceOfType<InvalidOperationException>(await reported.Task.WaitAsync(lifetime.Token));
            Assert.AreEqual((ushort)200, (await Request(client, "/once", default, lifetime.Token)).StatusCode);
        }

        await lifetime.CancelAsync();
        await run;
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task ServerRequestCapacityReturns503AndRecovers()
    {
        using var lifetime = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSessionListener(listener, new RpcOptions { MaxInFlightRequests = 1 })
        {
            OnError = error => Assert.Fail(error.Message),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = async (flow, token) =>
                {
                    Message request = flow.Request;
                    if (request.Target == "/wait")
                    {
                        entered.SetResult();
                        await release.Task.WaitAsync(token);
                    }

                    await flow.RespondAsync(200, [], [], token);
                };
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token)))
        {
            Task<Message> first = Request(client, "/wait", default, lifetime.Token);
            await entered.Task.WaitAsync(lifetime.Token);
            Assert.AreEqual((ushort)503, (await Request(client, "/excess", default, lifetime.Token)).StatusCode);
            release.SetResult();
            Assert.AreEqual((ushort)200, (await first).StatusCode);
            Message after;
            do
            {
                after = await Request(client, "/after", default, lifetime.Token);
            }
            while (after.StatusCode == 503);
            Assert.AreEqual((ushort)200, after.StatusCode);
        }

        await lifetime.CancelAsync();
        await run;
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task ServerSessionCapacityClosesExcessConnectionAndReportsFailure()
    {
        using var lifetime = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var initialized = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSessionListener(listener, new RpcOptions { MaxSessions = 1 })
        {
            OnError = error => reported.TrySetResult(error),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = (flow, token) => flow.RespondAsync(200, [], [], token);
                initialized.SetResult();
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using ITransportConnection first = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        await initialized.Task.WaitAsync(lifetime.Token);
        await using ITransportConnection excess = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        Assert.IsNull(await excess.ReceiveAsync(lifetime.Token));
        Assert.IsInstanceOfType<InvalidOperationException>(await reported.Task.WaitAsync(lifetime.Token));
        await lifetime.CancelAsync();
        await run;
    }

    [TestMethod]
    [DataRow(MessageType.Request)]
    [DataRow(MessageType.Notification)]
    [DataRow(MessageType.CancelResponse)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-002")]
    public async Task InvalidRequestFlowStatusFailsAllPendingRequests(MessageType type)
    {
        using var lifetime = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token));
        await using ITransportConnection peer = await listener.AcceptAsync(lifetime.Token);
        Task<Message> request = Request(client, "/x", default, lifetime.Token);
        Message received = new MessageReader(new RpcOptions().MessageLimits).Read((await peer.ReceiveAsync(lifetime.Token))!.Value);
        using var output = new MemoryStream();
        var writer = new MessageWriter(output, new RpcOptions().MessageLimits);
        await writer.WriteHeaderAsync(new(type, received.FlowId, 0, 200,
            "", "/x", "", [], []), lifetime.Token);
        writer.Complete();
        await peer.SendAsync(output.ToArray(), lifetime.Token);
        await Assert.ThrowsExactlyAsync<FormatException>(() => request);
        await Assert.ThrowsExactlyAsync<FormatException>(() => client.Completion);
        await Assert.ThrowsExactlyAsync<FormatException>(async () => await client.DisposeAsync());
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task SendFailureFaultsCompletionAndDoesNotReturnSuccessfulShutdown()
    {
        var client = new RpcSession(new SendFailureConnection());
        await Assert.ThrowsExactlyAsync<IOException>(() => Request(client, "/x", default, TestContext.CancellationToken));
        await Assert.ThrowsExactlyAsync<IOException>(() => client.Completion);
        await Assert.ThrowsExactlyAsync<IOException>(async () => await client.DisposeAsync());
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task SendFailureFollowedByEofFaultsCompletionAndDisposal()
    {
        var connection = new EofOnCancellationConnection();
        var client = new RpcSession(connection);
        IOException requestError = await Assert.ThrowsExactlyAsync<IOException>(() => Request(client, "/x", default, TestContext.CancellationToken));
        IOException completionError = await Assert.ThrowsExactlyAsync<IOException>(() => client.Completion);
        IOException disposalError = await Assert.ThrowsExactlyAsync<IOException>(async () => await client.DisposeAsync());
        Assert.AreSame(connection.Error, requestError);
        Assert.AreSame(requestError, completionError);
        Assert.AreSame(requestError, disposalError);
    }

    private sealed class EofOnCancellationConnection : ITransportConnection
    {
        internal IOException Error { get; } = new("Injected write failure before EOF.");

        public async ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            throw new InvalidOperationException("Unreachable receive completion.");
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) =>
            ValueTask.FromException(Error);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SendFailureConnection : ITransportConnection
    {
        public async ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Unreachable receive completion.");
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) =>
            ValueTask.FromException(new IOException("Injected write failure."));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static RpcSessionListener EchoServer(ITransportListener listener) => new(listener)
    {
        OnError = error => Assert.Fail(error.Message),
        OnSessionAsync = (session, _) =>
        {
            session.OnRequestFlowAsync = (flow, token) =>
                flow.RespondAsync(200, flow.Request.Payloads, [], token);
            return Task.CompletedTask;
        }
    };

    private static Task<Message> Request(RpcSession client, string target, ReadOnlyMemory<byte> arguments, CancellationToken token) =>
        client.Request(target, "", "", [], arguments, [], token);

    private CancellationTokenSource Timeout()
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        source.CancelAfter(TimeSpan.FromSeconds(15));
        return source;
    }

    private sealed class IntegerSerializer : IArgumentSerializer
    {
        internal int Calls { get; private set; }
        public ReadOnlyMemory<byte> Serialize<T>(T value)
        {
            Calls++;
            return value is int number ? new byte[] { checked((byte)number) } :
                throw new NotSupportedException("Only integer test arguments are supported.");
        }
    }

    public TestContext TestContext { get; set; }
}
