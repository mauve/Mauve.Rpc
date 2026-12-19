using System.Collections.Concurrent;
using System.Reflection;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Tests;

[TestClass]
public sealed class LongRunningTests
{
    private static object Connection(RpcSession session) =>
        typeof(RpcSession).GetField("current", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-005")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-006")]
    public async Task NotificationsAndRepeatedCancelsAreCorrelatedUntilFinalResponse()
    {
        const string traceParent = "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01";
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        ITransportConnection acceptor = await listener.AcceptAsync(timeout.Token);
        var firstCancel = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = Signal();
        var thirdCancel = Signal();
        var finish = Signal();
        var notifications = new ConcurrentQueue<ushort>();
        await using var receiver = new RpcSession(acceptor,
            onRequestFlowAsync: async (flow, token) =>
            {
                Assert.AreEqual(traceParent, flow.Request.TraceParent);
                await flow.NotifyAsync(0, [], [], token);
                await finish.Task.WaitAsync(token);
                await flow.NotifyAsync(0, [], [], token);
                await flow.RespondAsync(200, [], [], token);
            },
            onCancelAsync: async (request, cancel, respond, token) =>
            {
                Assert.AreEqual(traceParent, request.TraceParent);
                Assert.AreEqual(traceParent, cancel.TraceParent);
                if (cancel.MessageId == 1)
                {
                    firstCancel.SetResult(cancel.Payloads[0].Content.FirstSpan[0]);
                    await releaseFirst.Task.WaitAsync(token);
                    await respond(201, [], [], token);
                }
                else if (cancel.MessageId == 2)
                {
                    await respond(403, [], [], token);
                }
                else
                {
                    thirdCancel.SetResult();
                }
            });
        await using var initiator = new RpcSession(connector);
        RpcRequestFlow requestFlow = await initiator.StartRequestAsync("/long", "", traceParent, [],
            ReadOnlyMemory<byte>.Empty, [], (message, _) =>
            {
                Assert.AreEqual(traceParent, message.TraceParent);
                notifications.Enqueue(message.MessageId);
                return Task.CompletedTask;
            }, cancellationToken: timeout.Token);
        Task<RpcCancelResult> first = requestFlow.CancelAsync(new byte[] { 42 }, [], timeout.Token);
        Assert.AreEqual((byte)42, await firstCancel.Task.WaitAsync(timeout.Token));
        RpcCancelResult second = await requestFlow.CancelAsync(default, [], timeout.Token).WaitAsync(timeout.Token);
        Assert.AreEqual((ushort)2, second.Response!.MessageId);
        Assert.AreEqual((ushort)403, second.Response.StatusCode);
        Assert.AreEqual(traceParent, second.Response.TraceParent);
        Assert.IsFalse(second.Cancelled);
        releaseFirst.SetResult();
        RpcCancelResult accepted = await first.WaitAsync(timeout.Token);
        Assert.AreEqual((ushort)1, accepted.Response!.MessageId);
        Assert.AreEqual((ushort)201, accepted.Response.StatusCode);
        Assert.AreEqual(traceParent, accepted.Response.TraceParent);
        var callback = new TaskCompletionSource<RpcCancelResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task third = requestFlow.CancelAsync(default, [], result =>
        {
            callback.SetResult(result);
            return Task.CompletedTask;
        }, timeout.Token);
        await thirdCancel.Task.WaitAsync(timeout.Token);
        finish.SetResult();
        RpcCancelResult cancelled = await callback.Task.WaitAsync(timeout.Token);
        await third.WaitAsync(timeout.Token);
        Assert.IsTrue(cancelled.Cancelled);
        Assert.IsNull(cancelled.Response);
        Message response = await requestFlow.Response.WaitAsync(timeout.Token);
        Assert.AreEqual((ushort)200, response.StatusCode);
        Assert.AreEqual(traceParent, response.TraceParent);
        Assert.AreEqual(requestFlow.FlowId, response.FlowId);
        Assert.AreSequenceEqual(new ushort[] { 0, 0 }, [.. notifications]);
    }

    [TestMethod]
    [DataRow(RpcNotificationOverflowPolicy.FailFlow)]
    [DataRow(RpcNotificationOverflowPolicy.Drop)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-007")]
    public async Task FullNotificationQueueUsesSelectedPolicyWithoutBlockingOtherFlows(RpcNotificationOverflowPolicy policy)
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        ITransportConnection acceptor = await listener.AcceptAsync(timeout.Token);
        var entered = Signal();
        var release = Signal();
        var sent = Signal();
        await using var receiver = new RpcSession(acceptor,
            onRequestFlowAsync: async (flow, token) =>
            {
                if (flow.Request.Target == "/normal")
                {
                    await flow.RespondAsync(200, [], [], token);
                    return;
                }

                await flow.NotifyAsync(0, [], [], token);
                await entered.Task.WaitAsync(token);
                await flow.NotifyAsync(0, [], [], token);
                await flow.NotifyAsync(0, [], [], token);
                await flow.RespondAsync(200, [], [], token);
                sent.SetResult();
            });
        await using var initiator = new RpcSession(connector, new RpcOptions { NotificationQueueCapacity = 1 });
        int delivered = 0;
        RpcRequestFlow requestFlow = await initiator.StartRequestAsync("/long", "", "", [],
            default, [], async (_, token) =>
            {
                if (Interlocked.Increment(ref delivered) == 1)
                {
                    entered.SetResult();
                    await release.Task.WaitAsync(token);
                }
            }, policy, timeout.Token);
        await sent.Task.WaitAsync(timeout.Token);
        Message ordinary = await initiator.Request("/normal", "", "", [], ReadOnlyMemory<byte>.Empty, [], timeout.Token);
        Assert.AreEqual((ushort)200, ordinary.StatusCode);
        if (policy == RpcNotificationOverflowPolicy.FailFlow)
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => requestFlow.Response.WaitAsync(timeout.Token));
        }
        else
        {
            while (requestFlow.DroppedNotifications == 0)
            {
                await Task.Delay(1, timeout.Token);
            }

            Assert.IsFalse(requestFlow.Response.IsCompleted);
        }

        release.SetResult();
        if (policy == RpcNotificationOverflowPolicy.Drop)
        {
            Assert.AreEqual((ushort)200, (await requestFlow.Response.WaitAsync(timeout.Token)).StatusCode);
            Assert.AreEqual(1L, requestFlow.DroppedNotifications);
            Assert.AreEqual(2, delivered);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-006")]
    public async Task OutstandingCancellationLimitIsReleasedByFinalResponse()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        ITransportConnection acceptor = await listener.AcceptAsync(timeout.Token);
        var cancelReceived = Signal();
        var finish = Signal();
        await using var receiver = new RpcSession(acceptor,
            onRequestFlowAsync: async (flow, token) =>
            {
                await flow.NotifyAsync(0, [], [], token);
                await finish.Task.WaitAsync(token);
                await flow.RespondAsync(200, [], [], token);
            },
            onCancelAsync: (_, _, _, _) =>
            {
                cancelReceived.SetResult();
                return Task.CompletedTask;
            });
        await using var initiator = new RpcSession(connector, new RpcOptions { MaxPendingCancellationsPerFlow = 1 });
        RpcRequestFlow requestFlow = await initiator.StartRequestAsync("/long", "", "", [],
            default, [], null, cancellationToken: timeout.Token);
        Task<RpcCancelResult> first = requestFlow.CancelAsync(default, [], timeout.Token);
        await cancelReceived.Task.WaitAsync(timeout.Token);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => requestFlow.CancelAsync(default, [], timeout.Token));
        finish.SetResult();
        Assert.IsTrue((await first.WaitAsync(timeout.Token)).Cancelled);
        Assert.AreEqual((ushort)200, (await requestFlow.Response.WaitAsync(timeout.Token)).StatusCode);
        Assert.AreEqual(1L, requestFlow.DroppedNotifications);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-006")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-007")]
    public async Task FinalResponseCompletesCancelBeforeBlockedNotificationsDrain()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        ITransportConnection acceptor = await listener.AcceptAsync(timeout.Token);
        var entered = Signal();
        var release = Signal();
        var cancelReceived = Signal();
        await using var receiver = new RpcSession(acceptor,
            onRequestFlowAsync: async (flow, token) =>
            {
                await flow.NotifyAsync(0, [], [], token);
                await cancelReceived.Task.WaitAsync(token);
                await flow.RespondAsync(200, [], [], token);
            },
            onCancelAsync: (_, _, _, _) =>
            {
                cancelReceived.SetResult();
                return Task.CompletedTask;
            });
        await using var initiator = new RpcSession(connector);
        RpcRequestFlow requestFlow = await initiator.StartRequestAsync("/long", "", "", [],
            default, [], async (_, token) =>
            {
                entered.SetResult();
                await release.Task.WaitAsync(token);
            }, cancellationToken: timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        RpcCancelResult cancel = await requestFlow.CancelAsync(default, [], timeout.Token).WaitAsync(timeout.Token);
        Assert.IsTrue(cancel.Cancelled);
        Assert.IsFalse(requestFlow.Response.IsCompleted);
        release.SetResult();
        Assert.AreEqual((ushort)200, (await requestFlow.Response.WaitAsync(timeout.Token)).StatusCode);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-004")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-005")]
    public async Task OppositePeersCanUseTheSameFlowIdForLongRunningRequests()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        ITransportConnection acceptor = await listener.AcceptAsync(timeout.Token);
        var firstEntered = Signal();
        var secondEntered = Signal();
        async Task Handle(RpcIncomingRequestFlow flow, TaskCompletionSource entered, CancellationToken token)
        {
            entered.SetResult();
            await Task.WhenAll(firstEntered.Task, secondEntered.Task).WaitAsync(token);
            await flow.NotifyAsync(0, [], [], token);
            await flow.RespondAsync(200, [], [], token);
        }

        await using var first = new RpcSession(connector, onRequestFlowAsync: (flow, token) => Handle(flow, firstEntered, token));
        await using var second = new RpcSession(acceptor, onRequestFlowAsync: (flow, token) => Handle(flow, secondEntered, token));
        int firstNotifications = 0;
        int secondNotifications = 0;
        Task<RpcRequestFlow> one = first.StartRequestAsync("/one", "", "", [], default, [],
            (_, _) => { Interlocked.Increment(ref firstNotifications); return Task.CompletedTask; }, cancellationToken: timeout.Token);
        Task<RpcRequestFlow> two = second.StartRequestAsync("/two", "", "", [], default, [],
            (_, _) => { Interlocked.Increment(ref secondNotifications); return Task.CompletedTask; }, cancellationToken: timeout.Token);
        RpcRequestFlow[] flows = await Task.WhenAll(one, two).WaitAsync(timeout.Token);
        Assert.AreEqual(flows[0].FlowId, flows[1].FlowId);
        Message[] responses = await Task.WhenAll(flows.Select(flow => flow.Response)).WaitAsync(timeout.Token);
        Assert.IsTrue(responses.All(response => response.StatusCode == 200));
        Assert.AreEqual(1, firstNotifications);
        Assert.AreEqual(1, secondNotifications);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-006")]
    public async Task LateCancellationResponseIsIgnoredAfterFinalResponse()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        await using ITransportConnection peer = await listener.AcceptAsync(timeout.Token);
        await using var initiator = new RpcSession(connector);
        var reader = new MessageReader(new RpcOptions().MessageLimits);
        RpcRequestFlow requestFlow = await initiator.StartRequestAsync("/long", "", "", [],
            default, [], null, cancellationToken: timeout.Token);
        Message request = reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value);
        Task<RpcCancelResult> cancel = requestFlow.CancelAsync(default, [], timeout.Token);
        Message can = reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value);
        await SendFrameAsync(peer, MessageType.Response, request.FlowId, request.MessageId, 200, timeout.Token);
        Assert.IsTrue((await cancel.WaitAsync(timeout.Token)).Cancelled);
        await requestFlow.Response.WaitAsync(timeout.Token);
        await SendFrameAsync(peer, MessageType.CancelResponse, can.FlowId, can.MessageId, 201, timeout.Token);
        Task<Message> next = initiator.Request("/next", "", "", [], ReadOnlyMemory<byte>.Empty, [], timeout.Token);
        Message nextRequest = reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value);
        await SendFrameAsync(peer, MessageType.Response, nextRequest.FlowId, nextRequest.MessageId, 200, timeout.Token);
        Assert.AreEqual((ushort)200, (await next.WaitAsync(timeout.Token)).StatusCode);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-006")]
    public async Task FinalResponseCompletesCancelCallbackWhileSendIsStillFinishing()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        await using ITransportConnection peer = await listener.AcceptAsync(timeout.Token);
        var transport = new DelayedCancelTransport(connector);
        await using var initiator = new RpcSession(transport);
        var reader = new MessageReader(new RpcOptions().MessageLimits);
        RpcRequestFlow requestFlow = await initiator.StartRequestAsync("/long", "", "", [],
            default, [], null, cancellationToken: timeout.Token);
        Message request = reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value);
        Task<RpcCancelResult> cancel = requestFlow.CancelAsync(default, [], timeout.Token);
        await transport.Sent.Task.WaitAsync(timeout.Token);
        Message can = reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value);
        Assert.AreEqual(MessageType.Cancel, can.MessageType);
        await SendFrameAsync(peer, MessageType.Response, request.FlowId, request.MessageId, 200, timeout.Token);
        Assert.IsTrue((await cancel.WaitAsync(timeout.Token)).Cancelled);
        transport.Release.SetResult();
        Assert.AreEqual((ushort)200, (await requestFlow.Response.WaitAsync(timeout.Token)).StatusCode);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-006")]
    public async Task PeerEofClosesTransportBeforeWaitingForFinishedFlowWrites()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        ITransportConnection peer = await listener.AcceptAsync(timeout.Token);
        var transport = new DelayedCancelTransport(connector);
        await using var initiator = new RpcSession(transport);
        var reader = new MessageReader(new RpcOptions().MessageLimits);
        RpcRequestFlow requestFlow = await initiator.StartRequestAsync("/long", "", "", [],
            default, [], null, cancellationToken: timeout.Token);
        Message request = reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value);
        Task<RpcCancelResult> cancel = requestFlow.CancelAsync(default, [], timeout.Token);
        await transport.Sent.Task.WaitAsync(timeout.Token);
        Assert.IsNotNull(await peer.ReceiveAsync(timeout.Token));
        await SendFrameAsync(peer, MessageType.Response, request.FlowId, request.MessageId, 200, timeout.Token);
        Assert.IsTrue((await cancel.WaitAsync(timeout.Token)).Cancelled);
        await peer.DisposeAsync();
        await initiator.Completion.WaitAsync(timeout.Token);
        Assert.AreEqual((ushort)200, (await requestFlow.Response.WaitAsync(timeout.Token)).StatusCode);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-005")]
    public async Task CompletedFlowIdCanBeReusedWhilePreviousHandlerIsFinishing()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection peer = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        ITransportConnection acceptor = await listener.AcceptAsync(timeout.Token);
        int calls = 0;
        var release = Signal();
        await using var receiver = new RpcSession(acceptor, onRequestFlowAsync: async (flow, token) =>
        {
            int call = Interlocked.Increment(ref calls);
            await flow.RespondAsync(200, [], [], token);
            if (call == 1)
            {
                await release.Task.WaitAsync(token);
            }
        });
        var reader = new MessageReader(new RpcOptions().MessageLimits);
        await SendFrameAsync(peer, MessageType.Request, 1, 0, 0, timeout.Token);
        Message first = reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value);
        Assert.AreEqual(1u, first.FlowId);
        await SendFrameAsync(peer, MessageType.Request, 1, 0, 0, timeout.Token);
        Message second = reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value);
        Assert.AreEqual(1u, second.FlowId);
        Assert.AreEqual((ushort)200, second.StatusCode);
        Assert.AreEqual(2, calls);
        release.SetResult();
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-002")]
    public async Task DuplicateActiveFlowIdIsIgnored()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection peer = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        ITransportConnection acceptor = await listener.AcceptAsync(timeout.Token);
        var entered = Signal();
        var release = Signal();
        int calls = 0;
        await using var receiver = new RpcSession(acceptor, onRequestFlowAsync: async (flow, token) =>
        {
            Message request = flow.Request;
            Interlocked.Increment(ref calls);
            if (request.FlowId == 1)
            {
                entered.SetResult();
                await release.Task.WaitAsync(token);
            }

            await flow.RespondAsync(200, [], [], token);
        });
        var reader = new MessageReader(new RpcOptions().MessageLimits);
        await SendFrameAsync(peer, MessageType.Request, 1, 0, 0, timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        await SendFrameAsync(peer, MessageType.Request, 1, 0, 0, timeout.Token);
        await SendFrameAsync(peer, MessageType.Request, 2, 0, 0, timeout.Token);
        Assert.AreEqual(2u, reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value).FlowId);
        Assert.AreEqual(2, calls);
        release.SetResult();
        Assert.AreEqual(1u, reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value).FlowId);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-002")]
    public async Task OutboundFlowIdsWrapAndSkipInFlightIds()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        await using ITransportConnection peer = await listener.AcceptAsync(timeout.Token);
        await using var initiator = new RpcSession(connector);
        var reader = new MessageReader(new RpcOptions().MessageLimits);
        RpcRequestFlow first = await initiator.StartRequestAsync("/one", "", "", [], default, [], null,
            cancellationToken: timeout.Token);
        Assert.AreEqual(1u, reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value).FlowId);

        object engine = Connection(initiator);
        FieldInfo nextId = engine.GetType().GetField("nextId", BindingFlags.Instance | BindingFlags.NonPublic)!;
        nextId.SetValue(engine, uint.MaxValue);
        RpcRequestFlow last = await initiator.StartRequestAsync("/last", "", "", [], default, [], null,
            cancellationToken: timeout.Token);
        RpcRequestFlow wrapped = await initiator.StartRequestAsync("/wrapped", "", "", [], default, [], null,
            cancellationToken: timeout.Token);
        Assert.AreEqual(uint.MaxValue, reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value).FlowId);
        Assert.AreEqual(2u, reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value).FlowId);
        foreach (RpcRequestFlow flow in new[] { first, last, wrapped })
        {
            await SendFrameAsync(peer, MessageType.Response, flow.FlowId, 0, 200, timeout.Token);
            await flow.Response.WaitAsync(timeout.Token);
        }

        RpcRequestFlow barrier = await initiator.StartRequestAsync("/barrier", "", "", [], default, [], null,
            cancellationToken: timeout.Token);
        Assert.IsNotNull(await peer.ReceiveAsync(timeout.Token));
        await SendFrameAsync(peer, MessageType.Response, barrier.FlowId, 0, 200, timeout.Token);
        await barrier.Response.WaitAsync(timeout.Token);
        nextId.SetValue(engine, 1u);
        RpcRequestFlow reused = await initiator.StartRequestAsync("/reused", "", "", [], default, [], null,
            cancellationToken: timeout.Token);
        Assert.AreEqual(1u, reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value).FlowId);
        await SendFrameAsync(peer, MessageType.Response, reused.FlowId, 0, 200, timeout.Token);
        await reused.Response.WaitAsync(timeout.Token);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-002")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-006")]
    public async Task FinishedFlowIdStaysReservedUntilItsCancellationWriteFinishes()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        await using ITransportConnection peer = await listener.AcceptAsync(timeout.Token);
        var transport = new DelayedCancelTransport(connector);
        await using var initiator = new RpcSession(transport);
        var reader = new MessageReader(new RpcOptions().MessageLimits);
        RpcRequestFlow first = await initiator.StartRequestAsync("/one", "", "", [], default, [], null,
            cancellationToken: timeout.Token);
        Assert.AreEqual(1u, reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value).FlowId);
        Task<RpcCancelResult> cancel = first.CancelAsync(default, [], timeout.Token);
        await transport.Sent.Task.WaitAsync(timeout.Token);
        Assert.IsNotNull(await peer.ReceiveAsync(timeout.Token));
        await SendFrameAsync(peer, MessageType.Response, first.FlowId, 0, 200, timeout.Token);
        Assert.IsTrue((await cancel.WaitAsync(timeout.Token)).Cancelled);
        await first.Response.WaitAsync(timeout.Token);

        Connection(initiator).GetType().GetField("nextId", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Connection(initiator), 1u);
        RpcRequestFlow second = await initiator.StartRequestAsync("/two", "", "", [], default, [], null,
            cancellationToken: timeout.Token);
        Assert.AreEqual(2u, reader.Read((await peer.ReceiveAsync(timeout.Token))!.Value).FlowId);
        transport.Release.SetResult();
        await SendFrameAsync(peer, MessageType.Response, second.FlowId, 0, 200, timeout.Token);
        await second.Response.WaitAsync(timeout.Token);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-007")]
    public async Task AwaitedResponsesReleaseCapacityBeforeTheNextRequest(bool withNotifications)
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        ITransportConnection acceptor = await listener.AcceptAsync(timeout.Token);
        await using var receiver = new RpcSession(acceptor, onRequestFlowAsync: async (flow, token) =>
        {
            if (withNotifications)
            {
                await flow.NotifyAsync(0, [], [], token);
            }

            await flow.RespondAsync(200, [], [], token);
        });
        await using var initiator = new RpcSession(connector, new RpcOptions { MaxInFlightRequests = 1 });
        for (int index = 0; index < 100; index++)
        {
            RpcRequestFlow flow = await initiator.StartRequestAsync("/sequential", "", "", [], default, [],
                withNotifications ? (_, _) => Task.CompletedTask : null, cancellationToken: timeout.Token);
            Assert.AreEqual((ushort)200, (await flow.Response.WaitAsync(timeout.Token)).StatusCode);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-007")]
    public async Task PeerEofCancelsBlockedNotificationCleanupAfterFinalResponse()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        await using ITransportConnection peer = await listener.AcceptAsync(timeout.Token);
        await using var initiator = new RpcSession(connector);
        var entered = Signal();
        RpcRequestFlow flow = await initiator.StartRequestAsync("/long", "", "", [], default, [],
            async (_, token) =>
            {
                entered.SetResult();
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
            }, cancellationToken: timeout.Token);
        Assert.IsNotNull(await peer.ReceiveAsync(timeout.Token));
        await SendFrameAsync(peer, MessageType.Notification, flow.FlowId, 0, 0, timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        Task<RpcCancelResult> cancel = flow.CancelAsync(default, [], timeout.Token);
        Assert.IsNotNull(await peer.ReceiveAsync(timeout.Token));
        await SendFrameAsync(peer, MessageType.Response, flow.FlowId, 0, 200, timeout.Token);
        Assert.IsTrue((await cancel.WaitAsync(timeout.Token)).Cancelled);
        await peer.DisposeAsync();
        await initiator.Completion.WaitAsync(timeout.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(() => flow.Response);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-007")]
    public async Task ShutdownReleasesFailedFlowsAfterNotificationDeliveryStops(bool peerDisconnects)
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        await using ITransportConnection peer = await listener.AcceptAsync(timeout.Token);
        var entered = Signal();
        var stopped = Signal();
        var initiator = new RpcSession(connector, new RpcOptions { NotificationQueueCapacity = 1 },
            onRequestFlowAsync: (flow, token) => flow.RespondAsync(200, [], [], token));
        try
        {
            RpcRequestFlow flow = await initiator.StartRequestAsync("/long", "", "", [], default, [],
                async (_, token) =>
                {
                    entered.SetResult();
                    try
                    {
                        await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
                    }
                    finally
                    {
                        stopped.SetResult();
                    }
                }, cancellationToken: timeout.Token);
            Assert.IsNotNull(await peer.ReceiveAsync(timeout.Token));
            await SendFrameAsync(peer, MessageType.Notification, flow.FlowId, 0, 0, timeout.Token);
            await entered.Task.WaitAsync(timeout.Token);
            await SendFrameAsync(peer, MessageType.Notification, flow.FlowId, 0, 0, timeout.Token);
            await SendFrameAsync(peer, MessageType.Request, 1, 0, 0, timeout.Token);
            Assert.IsNotNull(await peer.ReceiveAsync(timeout.Token));
            var pending = (Dictionary<uint, RpcRequestFlow>)Connection(initiator).GetType()
                .GetField("pending", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Connection(initiator))!;
            Assert.HasCount(1, pending);

            if (peerDisconnects)
            {
                await peer.DisposeAsync();
                await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => initiator.Completion.WaitAsync(timeout.Token));
                await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => flow.Response);
            }
            else
            {
                await initiator.DisposeAsync().AsTask().WaitAsync(timeout.Token);
                await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => flow.Response);
            }

            Assert.IsTrue(stopped.Task.IsCompletedSuccessfully);
            Assert.IsEmpty(pending);
        }
        finally
        {
            if (initiator.Completion.IsFaulted)
            {
                await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => initiator.DisposeAsync().AsTask());
            }
            else
            {
                await initiator.DisposeAsync();
            }
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-002")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-007")]
    public async Task DuplicateFinalResponsesPreserveTheOriginalResultAndItsCapacityReservation()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        await using ITransportConnection peer = await listener.AcceptAsync(timeout.Token);
        var entered = Signal();
        var release = Signal();
        await using var initiator = new RpcSession(connector, new RpcOptions { MaxInFlightRequests = 1 },
            onRequestFlowAsync: (flow, token) => flow.RespondAsync(200, [], [], token));
        RpcRequestFlow first = await initiator.StartRequestAsync("/long", "", "", [], default, [],
            async (_, token) =>
            {
                entered.SetResult();
                await release.Task.WaitAsync(token);
            }, cancellationToken: timeout.Token);
        Assert.IsNotNull(await peer.ReceiveAsync(timeout.Token));
        await SendFrameAsync(peer, MessageType.Notification, first.FlowId, 0, 0, timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        await SendFrameAsync(peer, MessageType.Response, first.FlowId, 0, 200, timeout.Token);
        for (int index = 0; index < 100; index++)
        {
            await SendFrameAsync(peer, MessageType.Response, first.FlowId, 0, 400, timeout.Token);
        }

        await SendFrameAsync(peer, MessageType.Request, 1, 0, 0, timeout.Token);
        Assert.IsNotNull(await peer.ReceiveAsync(timeout.Token));
        Assert.IsFalse(first.Response.IsCompleted);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => initiator.StartRequestAsync(
            "/full", "", "", [], default, [], null, cancellationToken: timeout.Token));
        release.SetResult();
        Assert.AreEqual((ushort)200, (await first.Response.WaitAsync(timeout.Token)).StatusCode);
        Connection(initiator).GetType().GetField("nextId", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Connection(initiator), first.FlowId);
        RpcRequestFlow next = await initiator.StartRequestAsync("/next", "", "", [], default, [], null,
            cancellationToken: timeout.Token);
        Assert.AreEqual(first.FlowId, next.FlowId);
        Assert.IsNotNull(await peer.ReceiveAsync(timeout.Token));
        await SendFrameAsync(peer, MessageType.Response, next.FlowId, 0, 200, timeout.Token);
        Assert.AreEqual((ushort)200, (await next.Response.WaitAsync(timeout.Token)).StatusCode);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-001")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-005")]
    public async Task GuaranteedUnsentNotificationCancellationPreservesTheConnection()
    {
        using var timeout = Timeout();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        ITransportConnection acceptor = await listener.AcceptAsync(timeout.Token);
        var transport = new CanceledNotificationTransport(acceptor);
        await using var receiver = new RpcSession(transport, onRequestFlowAsync: async (flow, token) =>
        {
            if (flow.Request.Target == "/long")
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancel.Token);
                await Assert.ThrowsExactlyAsync<TransportSendCanceledException>(() => flow.NotifyAsync(0, [], [], linked.Token));
                await flow.RespondAsync(499, [], [], token);
            }
            else
            {
                await flow.RespondAsync(200, [], [], token);
            }
        });
        await using var initiator = new RpcSession(connector);
        Task<Message> request = initiator.Request("/long", "", "", [], ReadOnlyMemory<byte>.Empty, [], timeout.Token);
        await transport.Started.Task.WaitAsync(timeout.Token);
        await cancel.CancelAsync();
        Assert.AreEqual((ushort)499, (await request.WaitAsync(timeout.Token)).StatusCode);
        Message next = await initiator.Request("/next", "", "", [], ReadOnlyMemory<byte>.Empty, [], timeout.Token);
        Assert.AreEqual((ushort)200, next.StatusCode);
    }

    private sealed class CanceledNotificationTransport(ITransportConnection inner) : ITransportConnection
    {
        internal TaskCompletionSource Started { get; } = Signal();
        public ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken) => inner.ReceiveAsync(cancellationToken);

        public async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            if (new MessageReader(new RpcOptions().MessageLimits).Read(frame).MessageType == MessageType.Notification)
            {
                Started.SetResult();
                try
                {
                    await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
                {
                    throw new TransportSendCanceledException(error, cancellationToken);
                }
            }

            await inner.SendAsync(frame, cancellationToken);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class DelayedCancelTransport(ITransportConnection inner) : ITransportConnection
    {
        internal TaskCompletionSource Sent { get; } = Signal();
        internal TaskCompletionSource Release { get; } = Signal();

        public ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken) => inner.ReceiveAsync(cancellationToken);

        public async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            Message message = new MessageReader(new RpcOptions().MessageLimits).Read(frame);
            await inner.SendAsync(frame, cancellationToken);
            if (message.MessageType == MessageType.Cancel)
            {
                Sent.SetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
        }

        public ValueTask DisposeAsync()
        {
            Release.TrySetResult();
            return inner.DisposeAsync();
        }
    }

    private static async Task SendFrameAsync(ITransportConnection connection, MessageType type, uint flowId,
        ushort messageId, ushort status, CancellationToken token)
    {
        using var stream = new MemoryStream();
        var writer = new MessageWriter(stream, new RpcOptions().MessageLimits);
        await writer.WriteHeaderAsync(new(type, flowId, messageId, status, "", "/long", "", [], []), token);
        writer.Complete();
        await connection.SendAsync(stream.ToArray(), token);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private CancellationTokenSource Timeout()
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        source.CancelAfter(TimeSpan.FromSeconds(15));
        return source;
    }

    public TestContext TestContext { get; set; }
}
