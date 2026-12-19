using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading.Channels;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Tests;

[TestClass]
public sealed class SessionFactoryTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task FactoryStartsBothDirectionsAndExplicitStartRejectsDuplicates()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var errors = new ConcurrentQueue<Exception>();
        var reverse = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listenerFactory = new RpcSessionFactory(new TcpTransportFactory())
        {
            OnError = errors.Enqueue,
            ConfigureSession = session => session.OnRequestFlowAsync = Echo,
            OnConnectedAsync = async (session, token) =>
                reverse.SetResult(await session.Request("/reverse", "", "", [], default, [], token))
        };
        await using var listener = listenerFactory.Listen(new Uri("tcp://127.0.0.1:0/"));
        var connectingFactory = new RpcSessionFactory(new TcpTransportFactory())
        {
            ConfigureSession = session => session.OnRequestFlowAsync = Echo
        };
        await using var session = connectingFactory.CreateSession(listener.Endpoint);
        Assert.AreEqual(RpcSessionState.Created, session.State);
        Assert.Throws<IOException>(() => session.Request("/offline", "", "", [], default, [], timeout.Token));
        session.Start();
        Assert.Throws<InvalidOperationException>(session.Start);
        await session.FirstReady.WaitAsync(timeout.Token);
        Assert.AreEqual((ushort)200, (await reverse.Task.WaitAsync(timeout.Token)).StatusCode);
        Assert.AreEqual((ushort)200, (await session.Request("/forward", "", "", [], default, [], timeout.Token)).StatusCode);
        await listener.DisposeAsync();
        await session.Completion.WaitAsync(timeout.Token);
        Assert.IsEmpty(errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-004")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task ResolutionAndConfigurationFailBeforeAcquisitionAndOwnedConnectionsAreDisposed()
    {
        var provider = new CountingProvider();
        var factory = new RpcSessionFactory(provider);
        Assert.Throws<NotSupportedException>(() => factory.CreateSession(new Uri("other://host/")));
        Assert.Throws<ArgumentException>(() => factory.CreateSession(new Uri("relative", UriKind.Relative)));
        Assert.Throws<InvalidOperationException>(() => new RpcSessionFactory(provider, provider).CreateSession(new Uri("test://host/")));
        Assert.Throws<InvalidOperationException>(() => factory.Listen(new Uri("test://host/")));
        Assert.AreEqual(0, provider.Calls);
        var transport = new ControlledConnection();
        await using (var unstarted = factory.CreateSession(transport))
        {
            Assert.AreEqual(0, transport.Reads);
        }
        Assert.AreEqual(1, transport.Disposals);
        var configured = new RpcSessionFactory { ConfigureSession = _ => throw new InvalidOperationException("setup") };
        var rejected = new ControlledConnection();
        var failed = configured.CreateSession(rejected);
        failed.Start();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => failed.FirstReady);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => failed.DisposeAsync().AsTask());
        Assert.AreEqual(1, rejected.Disposals);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task ReconnectKeepsTheSessionButFailsOldFlowsAndNeverReplays()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var first = new ControlledConnection();
        var second = new ControlledConnection();
        var attempts = Channel.CreateUnbounded<int>();
        int dials = 0;
        var factory = new RpcSessionFactory
        {
            Reconnect = FastRetry(),
            OnConnectedAsync = (_, _) =>
            {
                attempts.Writer.TryWrite(dials);
                return Task.CompletedTask;
            }
        };
        await using var session = factory.CreateSession(_ => ValueTask.FromResult<ITransportConnection>(++dials == 1 ? first : second));
        var disconnected = new TaskCompletionSource<RpcDisconnectInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Disconnected += (_, info) => disconnected.TrySetResult(info);
        session.Start();
        await session.FirstReady.WaitAsync(timeout.Token);
        await attempts.Reader.ReadAsync(timeout.Token);
        RpcRequestFlow old = await session.StartRequestAsync("/old", "", "", [], default, [], null, cancellationToken: timeout.Token);
        first.End();
        RpcDisconnectInfo close = await disconnected.Task.WaitAsync(timeout.Token);
        Assert.IsTrue(close.WillRetry);
        await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => old.Response);
        Assert.AreEqual(2, await attempts.Reader.ReadAsync(timeout.Token));
        await WaitReady(session, timeout.Token);
        Assert.IsFalse(session.Completion.IsCompleted);
        Assert.AreEqual(0, second.Sends);
        Assert.AreEqual(1, first.Sends);
        Assert.AreEqual(1, first.Disposals);
        RpcRequestFlow fresh = await session.StartRequestAsync("/new", "", "", [], default, [], null, cancellationToken: timeout.Token);
        Assert.AreEqual(old.FlowId, fresh.FlowId);
        await session.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => fresh.Response);
        Assert.AreEqual(2, dials);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task InitialRetriesExhaustAndDisposalCancelsBackoffWithoutAnotherDial()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        int calls = 0;
        var clock = new DelayClock();
        var factory = new RpcSessionFactory
        {
            Reconnect = new RpcReconnectOptions
            {
                MaxRetries = 2,
                InitialDelay = TimeSpan.FromMilliseconds(100),
                MaxDelay = TimeSpan.FromMilliseconds(200)
            },
            TimeProvider = clock
        };
        var session = factory.CreateSession(_ =>
        {
            calls++;
            throw new IOException("dial");
        });
        session.Start();
        DelayClock.Timer first = await clock.Timers.Reader.ReadAsync(timeout.Token);
        Assert.IsTrue(first.Due >= TimeSpan.FromMilliseconds(50) && first.Due <= TimeSpan.FromMilliseconds(100));
        first.Fire();
        DelayClock.Timer second = await clock.Timers.Reader.ReadAsync(timeout.Token);
        Assert.IsTrue(second.Due >= TimeSpan.FromMilliseconds(100) && second.Due <= TimeSpan.FromMilliseconds(200));
        second.Fire();
        await Assert.ThrowsExactlyAsync<IOException>(() => session.FirstReady);
        await Assert.ThrowsExactlyAsync<IOException>(() => session.Completion);
        await Assert.ThrowsExactlyAsync<IOException>(() => session.DisposeAsync().AsTask());
        Assert.AreEqual(3, calls);

        calls = 0;
        var waiting = factory.CreateSession(_ => { calls++; throw new IOException("dial"); });
        waiting.Start();
        await clock.Timers.Reader.ReadAsync(timeout.Token);
        await waiting.DisposeAsync();
        Assert.AreEqual(1, calls);
        Assert.AreEqual(RpcSessionState.Closed, waiting.State);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task ProtocolAndSetupErrorsNeverRetryAndDirectConnectionsRemainOneShot()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        int calls = 0;
        var invalid = new ControlledConnection();
        var factory = new RpcSessionFactory { Reconnect = FastRetry() };
        var malformed = await factory.ConnectAsync(_ =>
        {
            calls++;
            return ValueTask.FromResult<ITransportConnection>(invalid);
        }, timeout.Token);
        invalid.Frames.Writer.TryWrite(new byte[] { 0 });
        await Assert.ThrowsExactlyAsync<FormatException>(() => malformed.Completion);
        await Assert.ThrowsExactlyAsync<FormatException>(() => malformed.DisposeAsync().AsTask());
        Assert.AreEqual(1, calls);

        calls = 0;
        var failing = new RpcSessionFactory
        {
            Reconnect = FastRetry(),
            OnConnectedAsync = (_, _) => throw new IOException("application setup")
        };
        await Assert.ThrowsExactlyAsync<IOException>(() => failing.ConnectAsync(_ =>
        {
            calls++;
            return ValueTask.FromResult<ITransportConnection>(new ControlledConnection());
        }, timeout.Token));
        Assert.AreEqual(1, calls);
        var direct = new ControlledConnection();
        await using var oneShot = await factory.ConnectAsync(direct, timeout.Token);
        direct.End();
        await oneShot.Completion.WaitAsync(timeout.Token);
        Assert.AreEqual(RpcSessionState.Closed, oneShot.State);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task OptionalDisconnectSignalCancelsInitializationAndDrainsItsCleanup()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new SignalingConnection();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleaned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new RpcSessionFactory
        {
            OnConnectedAsync = async (_, token) =>
            {
                entered.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { cleaned.SetResult(); }
            }
        };
        var session = factory.CreateSession(transport);
        session.Start();
        await entered.Task.WaitAsync(timeout.Token);
        transport.Signal.TrySetResult(new(TransportDisconnectReason.Failure, new IOException("gone")));
        await Assert.ThrowsExactlyAsync<IOException>(() => session.Completion.WaitAsync(timeout.Token));
        Assert.IsTrue(cleaned.Task.IsCompleted);
        await Assert.ThrowsExactlyAsync<IOException>(() => session.DisposeAsync().AsTask());
        Assert.AreEqual(1, transport.Disposals);
    }

    private static Task Echo(RpcIncomingRequestFlow flow, CancellationToken token) =>
        flow.RespondAsync(200, flow.Request.Payloads, [], token);

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task UnobservedCancellationHandlerFailureDoesNotReconnect()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var peers = Channel.CreateUnbounded<RpcSession>();
        var errors = new ConcurrentQueue<Exception>();
        var accepting = new RpcSessionFactory(new TcpTransportFactory())
        {
            OnError = errors.Enqueue,
            OnConnectedAsync = (session, _) => { peers.Writer.TryWrite(session); return Task.CompletedTask; }
        };
        await using var listener = accepting.Listen(new Uri("tcp://127.0.0.1:0/"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int dials = 0;
        var factory = new RpcSessionFactory
        {
            Reconnect = FastRetry(),
            ConfigureSession = session =>
            {
                session.OnRequestFlowAsync = async (_, token) =>
                {
                    entered.TrySetResult();
                    await Task.Delay(Timeout.Infinite, token);
                };
                session.OnCancelAsync = (_, _, _, _) => throw new InvalidOperationException("application");
            }
        };
        var connecting = await factory.ConnectAsync(async token =>
        {
            dials++;
            return await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: token);
        }, timeout.Token);
        RpcSession peer = await peers.Reader.ReadAsync(timeout.Token);
        RpcRequestFlow flow = await peer.StartRequestAsync("/work", "", "", [], default, [], null, cancellationToken: timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        Task<RpcCancelResult> cancel = flow.CancelAsync(default, [], timeout.Token);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => connecting.Completion.WaitAsync(timeout.Token));
        await Assert.ThrowsAsync<IOException>(() => flow.Response);
        try { await cancel; }
        catch (IOException) { /* Disconnect may interrupt transmission of the cancellation itself. */ }
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => connecting.DisposeAsync().AsTask());
        Assert.AreEqual(1, dials);
        await listener.DisposeAsync();
        Assert.IsNotEmpty(errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task CancelingConnectDrainsDialButDoesNotCancelAnAlreadyReturnedSession()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cleaned = false;
        var factory = new RpcSessionFactory
        {
            OnConnectedAsync = (session, _) =>
            {
                Assert.Throws<InvalidOperationException>(session.Start);
                return Task.CompletedTask;
            }
        };
        Task<RpcSession> connecting = factory.ConnectAsync(async token =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { cleaned = true; }
            return new ControlledConnection();
        }, cancellation.Token);
        await entered.Task.WaitAsync(timeout.Token);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => connecting);
        Assert.IsTrue(cleaned);
        var transport = new ControlledConnection();
        using var afterHandoff = new CancellationTokenSource();
        await using var session = await factory.ConnectAsync(transport, afterHandoff.Token);
        afterHandoff.Cancel();
        Assert.AreEqual(RpcSessionState.Ready, session.State);
        Assert.IsFalse(session.Completion.IsCompleted);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task FatalSendOnTransportWithoutCloseSignalReconnectsButObserverFailureIsTerminal()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var first = new ControlledConnection { FailSend = true };
        var second = new ControlledConnection();
        int dials = 0;
        var factory = new RpcSessionFactory { Reconnect = FastRetry() };
        await using (var session = await factory.ConnectAsync(_ =>
            ValueTask.FromResult<ITransportConnection>(++dials == 1 ? first : second), timeout.Token))
        {
            await Assert.ThrowsExactlyAsync<IOException>(() => session.Request("/failed-send", "", "", [], default, [], timeout.Token));
            while (dials < 2) { await Task.Delay(1, timeout.Token); }
            await WaitReady(session, timeout.Token);
            Assert.AreEqual(0, second.Sends);
        }
        dials = 0;
        var transport = new ControlledConnection();
        var observing = factory.CreateSession(_ => { dials++; return ValueTask.FromResult<ITransportConnection>(transport); });
        observing.Disconnected += (_, _) => throw new InvalidOperationException("observer");
        observing.Start();
        await observing.FirstReady.WaitAsync(timeout.Token);
        transport.End();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => observing.Completion.WaitAsync(timeout.Token));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => observing.DisposeAsync().AsTask());
        Assert.AreEqual(1, dials);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task RetryBudgetSurvivesFlappingAndResetsOnlyAfterStableReady(bool stable, bool delayedCleanup)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new DelayClock();
        var connections = Enumerable.Range(0, 3).Select(_ => new ControlledConnection
        {
            OnDispose = delayedCleanup ? () => clock.Advance(TimeSpan.FromSeconds(31)) : null
        }).ToArray();
        int dials = 0;
        var factory = new RpcSessionFactory
        {
            TimeProvider = clock,
            Reconnect = new RpcReconnectOptions
            {
                MaxRetries = 1,
                InitialDelay = TimeSpan.FromMilliseconds(100),
                MaxDelay = TimeSpan.FromMilliseconds(100)
            }
        };
        var session = factory.CreateSession(_ => ValueTask.FromResult<ITransportConnection>(connections[dials++]));
        session.Start();
        await session.FirstReady.WaitAsync(timeout.Token);
        connections[0].End();
        DelayClock.Timer retry = await clock.Timers.Reader.ReadAsync(timeout.Token);
        Assert.AreEqual(RpcSessionState.Reconnecting, session.State);
        Assert.Throws<IOException>(() => session.Request("/offline", "", "", [], default, [], timeout.Token));
        retry.Fire();
        while (dials < 2) { await Task.Delay(1, timeout.Token); }
        await WaitReady(session, timeout.Token);
        if (stable) { clock.Advance(TimeSpan.FromSeconds(30)); }
        connections[1].End();
        if (stable)
        {
            (await clock.Timers.Reader.ReadAsync(timeout.Token)).Fire();
            while (dials < 3) { await Task.Delay(1, timeout.Token); }
            await WaitReady(session, timeout.Token);
            await session.DisposeAsync();
            Assert.AreEqual(3, dials);
        }
        else
        {
            await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => session.Completion.WaitAsync(timeout.Token));
            await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => session.DisposeAsync().AsTask());
            Assert.AreEqual(2, dials);
        }
    }
    private static RpcReconnectOptions FastRetry() => new()
    {
        InitialDelay = TimeSpan.FromMilliseconds(1),
        MaxDelay = TimeSpan.FromMilliseconds(2)
    };

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task AcceptedConnectionCanceledBeforeStartIsDisposedWithoutStartingReader()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = new CancellationTokenSource();
        var transport = new ControlledConnection();
        var errors = new ConcurrentQueue<Exception>();
        await using var listener = new RpcSessionListener(new SingleListener(transport))
        {
            OnError = errors.Enqueue,
            OnSessionAsync = (_, _) => Task.CompletedTask,
            ConfigureSession = _ => stop.Cancel()
        };
        await listener.RunAsync(stop.Token).WaitAsync(timeout.Token);
        Assert.AreEqual(1, transport.Disposals);
        Assert.AreEqual(0, transport.Reads);
        Assert.IsEmpty(errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task PeerEofDuringInitializationCancelsCleanupAndRetriesUntilFirstReady()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var first = new ControlledConnection();
        var second = new ControlledConnection();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cleaned = false;
        int dials = 0;
        var factory = new RpcSessionFactory
        {
            Reconnect = FastRetry(),
            OnConnectedAsync = async (_, token) =>
            {
                if (dials == 1)
                {
                    entered.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite, token); }
                    finally { cleaned = true; }
                }
            }
        };
        await using var session = factory.CreateSession(_ => ValueTask.FromResult<ITransportConnection>(++dials == 1 ? first : second));
        session.Start();
        await entered.Task.WaitAsync(timeout.Token);
        first.End();
        await session.FirstReady.WaitAsync(timeout.Token);
        Assert.IsTrue(cleaned);
        Assert.AreEqual(2, dials);
        Assert.AreEqual(RpcSessionState.Ready, session.State);
        Assert.IsFalse(session.Completion.IsCompleted);
    }

    [TestMethod]
    [DataRow(TransportDisconnectReason.PeerClosed, false)]
    [DataRow(TransportDisconnectReason.PeerClosed, true)]
    [DataRow(TransportDisconnectReason.Failure, false)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task SignalOnlyClosePreservesIdleEofAndFaultsPendingOrFailedConnections(TransportDisconnectReason reason, bool pending)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var transport = new SignalingConnection();
        var session = await new RpcSessionFactory().ConnectAsync(transport, timeout.Token);
        RpcRequestFlow? flow = pending ? await session.StartRequestAsync("/pending", "", "", [], default, [], null,
            cancellationToken: timeout.Token) : null;
        transport.Signal.TrySetResult(new(reason));
        if (pending || reason == TransportDisconnectReason.Failure)
        {
            await Assert.ThrowsAsync<IOException>(() => session.Completion.WaitAsync(timeout.Token));
            await Assert.ThrowsAsync<IOException>(() => session.DisposeAsync().AsTask());
            if (flow is not null) { await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => flow.Response); }
        }
        else
        {
            await session.Completion.WaitAsync(timeout.Token);
            await session.DisposeAsync();
        }
        Assert.AreEqual(1, transport.Disposals);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task CleanupAndTransportShapedObserverFailuresNeverReconnect(bool throwingObserver)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var peers = Channel.CreateUnbounded<RpcSession>();
        var errors = new ConcurrentQueue<Exception>();
        var accepting = new RpcSessionFactory(new TcpTransportFactory())
        {
            OnError = errors.Enqueue,
            OnConnectedAsync = (session, _) => { peers.Writer.TryWrite(session); return Task.CompletedTask; }
        };
        await using var listener = accepting.Listen(new Uri("tcp://127.0.0.1:0/"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int dials = 0;
        var factory = new RpcSessionFactory
        {
            Reconnect = FastRetry(),
            OnError = throwingObserver ? _ => throw new IOException("observer") : null,
            ConfigureSession = session => session.OnRequestFlowAsync = async (_, token) =>
            {
                entered.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { throw new InvalidOperationException("cleanup"); }
            }
        };
        var connecting = await factory.ConnectAsync(async token =>
        {
            dials++;
            return await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: token);
        }, timeout.Token);
        RpcSession peer = await peers.Reader.ReadAsync(timeout.Token);
        RpcRequestFlow flow = await peer.StartRequestAsync("/work", "", "", [], default, [], null, cancellationToken: timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        await peer.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => flow.Response);
        if (throwingObserver)
        {
            await Assert.ThrowsExactlyAsync<IOException>(() => connecting.Completion.WaitAsync(timeout.Token));
            await Assert.ThrowsExactlyAsync<IOException>(() => connecting.DisposeAsync().AsTask());
        }
        else
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => connecting.Completion.WaitAsync(timeout.Token));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => connecting.DisposeAsync().AsTask());
        }
        Assert.AreEqual(1, dials);
        Assert.IsEmpty(errors);
    }
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task ConfigurationAndOwnedTransportCleanupFailuresAreBothPublished()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var configurationError = new InvalidOperationException("configuration");
        var cleanupError = new IOException("transport cleanup");
        var transport = new ControlledConnection { OnDispose = () => throw cleanupError };
        var factory = new RpcSessionFactory { ConfigureSession = _ => throw configurationError };
        var session = factory.CreateSession(transport);
        session.Start();
        AggregateException failure = await Assert.ThrowsExactlyAsync<AggregateException>(() => session.FirstReady.WaitAsync(timeout.Token));
        Assert.HasCount(2, failure.Flatten().InnerExceptions);
        Assert.Contains(configurationError, failure.Flatten().InnerExceptions);
        Assert.Contains(cleanupError, failure.Flatten().InnerExceptions);
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<AggregateException>(() => session.Completion));
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<AggregateException>(() => session.DisposeAsync().AsTask()));
        Assert.AreEqual(RpcSessionState.Faulted, session.State);
        Assert.AreEqual(0, transport.Reads);
        Assert.AreEqual(1, transport.Disposals);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task UnstartedDisposalFailureSettlesReadinessAndCompletion()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var cleanupError = new IOException("transport cleanup");
        var transport = new ControlledConnection { OnDispose = () => throw cleanupError };
        var session = new RpcSessionFactory().CreateSession(transport);
        Assert.AreSame(cleanupError, await Assert.ThrowsExactlyAsync<IOException>(() => session.DisposeAsync().AsTask()));
        Assert.AreSame(cleanupError, await Assert.ThrowsExactlyAsync<IOException>(() => session.FirstReady.WaitAsync(timeout.Token)));
        Assert.AreSame(cleanupError, await Assert.ThrowsExactlyAsync<IOException>(() => session.Completion.WaitAsync(timeout.Token)));
        Assert.AreSame(cleanupError, await Assert.ThrowsExactlyAsync<IOException>(() => session.DisposeAsync().AsTask()));
        Assert.AreEqual(RpcSessionState.Faulted, session.State);
        Assert.AreEqual(0, transport.Reads);
        Assert.AreEqual(1, transport.Disposals);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task InitializationCleanupFailureSurvivesLocalDisposalAndIdlePeerEof(bool peerEof, bool disposedFailure)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception cleanupError = disposedFailure ? new ObjectDisposedException("initialization cleanup") :
            new InvalidOperationException("initialization cleanup");
        var transport = new ControlledConnection();
        int dials = 0;
        var factory = new RpcSessionFactory
        {
            Reconnect = FastRetry(),
            OnConnectedAsync = async (_, token) =>
            {
                entered.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { throw cleanupError; }
            }
        };
        var session = factory.CreateSession(_ => { dials++; return ValueTask.FromResult<ITransportConnection>(transport); });
        session.Start();
        await entered.Task.WaitAsync(timeout.Token);
        if (peerEof)
        {
            transport.End();
        }
        else
        {
            Assert.AreSame(cleanupError, await Assert.ThrowsAsync<Exception>(() => session.DisposeAsync().AsTask()));
        }
        Assert.AreSame(cleanupError, await Assert.ThrowsAsync<Exception>(() => session.Completion.WaitAsync(timeout.Token)));
        Assert.AreSame(cleanupError, await Assert.ThrowsAsync<Exception>(() => session.FirstReady));
        Assert.AreSame(cleanupError, await Assert.ThrowsAsync<Exception>(() => session.DisposeAsync().AsTask()));
        Assert.AreEqual(RpcSessionState.Faulted, session.State);
        Assert.AreEqual(1, dials);
    }

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1, false)]
    [DataRow(2, false)]
    [DataRow(1, true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task LocalDisposalPreservesHandlerAndObserverCleanupFailures(int errorMode, bool responded)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var peers = Channel.CreateUnbounded<RpcSession>();
        var observed = new ConcurrentQueue<Exception>();
        var accepting = new RpcSessionFactory(new TcpTransportFactory())
        {
            OnError = observed.Enqueue,
            OnConnectedAsync = (session, _) => { peers.Writer.TryWrite(session); return Task.CompletedTask; }
        };
        await using var listener = accepting.Listen(new Uri("tcp://127.0.0.1:0/"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupError = new InvalidOperationException("handler cleanup");
        var observerError = new IOException("observer cleanup");
        Action<Exception>? observer = errorMode == 0 ? null :
            errorMode == 1 ? observed.Enqueue : _ => throw observerError;
        var factory = new RpcSessionFactory(new TcpTransportFactory())
        {
            OnError = observer,
            ConfigureSession = session => session.OnRequestFlowAsync = async (incoming, token) =>
            {
                if (responded) { await incoming.RespondAsync(200, [], [], token); }
                entered.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { throw cleanupError; }
            }
        };
        var session = await factory.ConnectAsync(listener.Endpoint, timeout.Token);
        RpcSession peer = await peers.Reader.ReadAsync(timeout.Token);
        RpcRequestFlow flow = await peer.StartRequestAsync("/work", "", "", [], default, [], null, cancellationToken: timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        if (responded) { Assert.AreEqual((ushort)200, (await flow.Response.WaitAsync(timeout.Token)).StatusCode); }
        Exception failure = errorMode == 2 ?
            await Assert.ThrowsExactlyAsync<IOException>(() => session.DisposeAsync().AsTask()) :
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.DisposeAsync().AsTask());
        Assert.AreSame(errorMode == 2 ? observerError : cleanupError, failure.GetBaseException());
        Assert.AreSame(failure, await Assert.ThrowsAsync<Exception>(() => session.Completion.WaitAsync(timeout.Token)));
        if (!responded) { await Assert.ThrowsAsync<IOException>(() => flow.Response); }
        Assert.AreEqual(RpcSessionState.Faulted, session.State);
        if (errorMode == 1) { Assert.Contains(cleanupError, observed); }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task ThrowingTransportDisposalStillDrainsTheReaderAndPreservesAllFailures()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transportError = new IOException("transport failure");
        var disposalError = new IOException("transport disposal");
        var readerError = new InvalidOperationException("reader cleanup");
        var transport = new DrainingConnection
        {
            CleanupError = readerError,
            OnDispose = () => { disposed.TrySetResult(); throw disposalError; }
        };
        var session = await new RpcSessionFactory().ConnectAsync(transport, timeout.Token);
        transport.Signal.TrySetResult(new(TransportDisconnectReason.Failure, transportError));
        await disposed.Task.WaitAsync(timeout.Token);
        await transport.Draining.Task.WaitAsync(timeout.Token);
        Task disposal = session.DisposeAsync().AsTask();
        Assert.IsFalse(session.Completion.IsCompleted);
        Assert.IsFalse(disposal.IsCompleted);
        transport.Release.SetResult();
        AggregateException failure = await Assert.ThrowsExactlyAsync<AggregateException>(() => session.Completion.WaitAsync(timeout.Token));
        Assert.HasCount(3, failure.Flatten().InnerExceptions);
        Assert.Contains(transportError, failure.Flatten().InnerExceptions);
        Assert.Contains(disposalError, failure.Flatten().InnerExceptions);
        Assert.Contains(readerError, failure.Flatten().InnerExceptions);
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<AggregateException>(() => disposal));
        Assert.AreEqual(RpcSessionState.Faulted, session.State);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task EofCancelsAndDrainsPausedCancellationWritesBeforeReconnect()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var first = new PausedSendConnection(cooperative: true, blockedWrite: 2);
        var second = new ControlledConnection();
        var clock = new DelayClock();
        int dials = 0;
        var factory = new RpcSessionFactory
        {
            TimeProvider = clock,
            Reconnect = new RpcReconnectOptions
            {
                InitialDelay = TimeSpan.FromMilliseconds(100),
                MaxDelay = TimeSpan.FromMilliseconds(100)
            }
        };
        var session = await factory.ConnectAsync(_ =>
            ValueTask.FromResult<ITransportConnection>(++dials == 1 ? first : second), timeout.Token);
        RpcRequestFlow flow = await session.StartRequestAsync("/blocked", "", "", [], default, [], null,
            cancellationToken: CancellationToken.None);
        Task<RpcCancelResult> cancellation = flow.CancelAsync(default, [], CancellationToken.None);
        await first.Sending.Task.WaitAsync(timeout.Token);
        first.End();
        await first.Canceled.Task.WaitAsync(timeout.Token);
        await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => cancellation.WaitAsync(timeout.Token));
        await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => flow.Response.WaitAsync(timeout.Token));
        Assert.IsFalse(clock.Timers.Reader.TryRead(out _));
        Assert.AreEqual(1, dials);
        first.Release.SetResult();
        (await clock.Timers.Reader.ReadAsync(timeout.Token)).Fire();
        await WaitReady(session, timeout.Token);
        Assert.AreEqual(2, dials);
        await session.DisposeAsync();
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task IdlePeerEofSuppressesOnlyTheLateTransportWriteAbortedByCleanup(int failureMode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception sendError = failureMode switch
        {
            1 => new ObjectDisposedException("transport"),
            2 => new AggregateException(new IOException("late write"), new ObjectDisposedException("transport")),
            _ => new IOException("Write aborted by peer-close cleanup.")
        };
        var transport = new LateSendFailureConnection(sendError) { OnDispose = () => disposed.TrySetResult() };
        var factory = new RpcSessionFactory
        {
            ConfigureSession = session => session.OnRequestFlowAsync = (flow, token) =>
                flow.NotifyAsync(0, [], [], token)
        };
        var session = await factory.ConnectAsync(transport, timeout.Token);
        await EnqueueRequestAsync(transport, 1, timeout.Token);
        await transport.Sending.Task.WaitAsync(timeout.Token);
        transport.End();
        await disposed.Task.WaitAsync(timeout.Token);
        Assert.IsFalse(session.Completion.IsCompleted);
        transport.Release.SetResult();
        await session.Completion.WaitAsync(timeout.Token);
        await session.DisposeAsync();
        Assert.AreEqual(RpcSessionState.Closed, session.State);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task SignaledAggregatesRetryOnlyWhenEveryCauseHasTransportOrigin(bool transportOnly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var failure = new AggregateException(new IOException("send"),
            transportOnly ? new IOException("read") : new InvalidOperationException("transport cleanup"));
        var first = new SignalingConnection();
        var second = new ControlledConnection();
        var disconnected = new TaskCompletionSource<RpcDisconnectInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int dials = 0;
        var factory = new RpcSessionFactory
        {
            Reconnect = FastRetry(),
            OnConnectedAsync = (_, _) => { if (dials == 2) { reconnected.SetResult(); } return Task.CompletedTask; }
        };
        var session = factory.CreateSession(_ => ValueTask.FromResult<ITransportConnection>(++dials == 1 ? first : second));
        session.Disconnected += (_, info) => disconnected.TrySetResult(info);
        session.Start();
        await session.FirstReady.WaitAsync(timeout.Token);
        first.Signal.SetResult(new(TransportDisconnectReason.Failure, failure));
        RpcDisconnectInfo close = await disconnected.Task.WaitAsync(timeout.Token);
        Assert.AreSame(failure, close.Error);
        Assert.AreEqual(transportOnly, close.WillRetry);
        if (transportOnly)
        {
            await reconnected.Task.WaitAsync(timeout.Token);
            await WaitReady(session, timeout.Token);
            Assert.AreEqual(2, dials);
            await session.DisposeAsync();
        }
        else
        {
            Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<AggregateException>(() => session.Completion.WaitAsync(timeout.Token)));
            Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<AggregateException>(() => session.DisposeAsync().AsTask()));
            Assert.AreEqual(1, dials);
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task StreamWriteFailurePrecedingCleanupEofSurvivesDelayedSignalMonitoring(bool notification, bool peerClosesFirst)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var frame = new MemoryStream();
        var writer = new MessageWriter(frame, new RpcOptions().MessageLimits);
        await writer.WriteHeaderAsync(new(MessageType.Request, 1, 0, 0, "", "/work", "", [], []), timeout.Token);
        writer.Complete();
        byte[] input = new byte[checked((int)frame.Length + 4)];
        BinaryPrimitives.WriteUInt32LittleEndian(input, checked((uint)frame.Length));
        frame.ToArray().CopyTo(input, 4);
        var writeError = new IOException("original stream write failure");
        var transport = new StreamTransportConnection(new FailingWriteInlineEofStream(input, writeError, peerClosesFirst));
        var allowWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new RpcSessionFactory
        {
            ConfigureSession = session => session.OnRequestFlowAsync = async (incoming, token) =>
            {
                await allowWrite.Task.WaitAsync(timeout.Token);
                object connection = typeof(RpcSession).GetField("current", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
                var gate = (Lock)connection.GetType().GetField("sync", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(connection)!;
                Task send;
                // Let inline cleanup EOF and write-error recording precede the queued signal monitor.
                lock (gate)
                {
                    send = notification ? incoming.NotifyAsync(0, [], [], token) : incoming.RespondAsync(200, [], [], token);
                }
                await send;
            }
        };
        RpcSession session = factory.CreateSession(transport);
        session.Start();
        try
        {
            await session.FirstReady.WaitAsync(timeout.Token);
            allowWrite.SetResult();
            if (peerClosesFirst)
            {
                await session.Completion.WaitAsync(timeout.Token);
                Assert.AreEqual(TransportDisconnectReason.PeerClosed, (await transport.Disconnected).Reason);
            }
            else
            {
                Assert.AreSame(writeError, await Assert.ThrowsExactlyAsync<IOException>(() => session.Completion.WaitAsync(timeout.Token)));
                Assert.AreSame(writeError, (await transport.Disconnected).Error);
            }
        }
        finally
        {
            if (session.Completion.IsFaulted)
            {
                Assert.AreSame(writeError, await Assert.ThrowsExactlyAsync<IOException>(() => session.DisposeAsync().AsTask()));
            }
            else
            {
                await session.DisposeAsync();
            }
        }
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task ConcurrentSendAndReadFailuresRetryOnlyWhenEveryCauseHasTransportOrigin(bool transportOnly, bool initializing)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var sendError = new IOException("send failure");
        Exception readError = transportOnly ? new IOException("read failure") : new InvalidOperationException("reader cleanup");
        var first = new DrainingConnection { WriteError = sendError, CleanupError = readError };
        var second = new ControlledConnection();
        var reconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource<RpcDisconnectInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        int dials = 0;
        var factory = new RpcSessionFactory
        {
            Reconnect = FastRetry(),
            OnConnectedAsync = async (session, token) =>
            {
                if (dials == 1 && initializing)
                {
                    await session.Request("/initialize", "", "", [], default, [], token);
                }
                if (dials == 2) { reconnected.SetResult(); }
            }
        };
        var session = factory.CreateSession(_ => ValueTask.FromResult<ITransportConnection>(++dials == 1 ? first : second));
        session.Disconnected += (_, info) => disconnected.TrySetResult(info);
        session.Start();
        if (!initializing)
        {
            await session.FirstReady.WaitAsync(timeout.Token);
            Assert.AreSame(sendError, await Assert.ThrowsExactlyAsync<IOException>(() =>
                session.Request("/fail", "", "", [], default, [], timeout.Token)));
        }
        await first.Draining.Task.WaitAsync(timeout.Token);
        Assert.IsFalse(session.Completion.IsCompleted);
        first.Release.SetResult();
        RpcDisconnectInfo close = await disconnected.Task.WaitAsync(timeout.Token);
        Assert.AreEqual(transportOnly, close.WillRetry);
        AggregateException failure = (AggregateException)close.Error!;
        Assert.HasCount(2, failure.Flatten().InnerExceptions);
        Assert.Contains(sendError, failure.Flatten().InnerExceptions);
        Assert.Contains(readError, failure.Flatten().InnerExceptions);
        if (transportOnly)
        {
            await reconnected.Task.WaitAsync(timeout.Token);
            await session.FirstReady.WaitAsync(timeout.Token);
            await WaitReady(session, timeout.Token);
            Assert.IsFalse(session.Completion.IsCompleted);
            Assert.AreEqual(2, dials);
            await session.DisposeAsync();
        }
        else
        {
            Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<AggregateException>(() => session.Completion.WaitAsync(timeout.Token)));
            Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<AggregateException>(() => session.DisposeAsync().AsTask()));
            Assert.AreEqual(1, dials);
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task EarlyResponseNotificationAndOverloadWriteFailuresSurviveDisposalInducedEof(bool notification, bool overload)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var sendError = new IOException("early write failure");
        var transport = new EarlyWriteFailureConnection(sendError);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new RpcSessionFactory
        {
            Options = new RpcOptions { MaxInFlightRequests = 1 },
            ConfigureSession = session => session.OnRequestFlowAsync = async (flow, token) =>
            {
                if (overload)
                {
                    entered.SetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }
                else if (notification)
                {
                    await flow.NotifyAsync(0, [], [], token);
                }
                else
                {
                    await flow.RespondAsync(200, [], [], token);
                }
            }
        };
        var session = await factory.ConnectAsync(transport, timeout.Token);
        await EnqueueRequestAsync(transport, 1, timeout.Token);
        if (overload)
        {
            await entered.Task.WaitAsync(timeout.Token);
            await EnqueueRequestAsync(transport, 2, timeout.Token);
        }
        await transport.EofObserved.Task.WaitAsync(timeout.Token);
        Assert.AreSame(sendError, await Assert.ThrowsExactlyAsync<IOException>(() => session.Completion.WaitAsync(timeout.Token)));
        Assert.AreSame(sendError, await Assert.ThrowsExactlyAsync<IOException>(() => session.DisposeAsync().AsTask()));
        Assert.AreEqual(RpcSessionState.Faulted, session.State);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task AcceptedInitializerCanDisposeItselfWhileExternalDisposalStillAwaitsCleanup(bool externalFirst)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var captured = new TaskCompletionSource<RpcSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        var selfDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var selfReturned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = new ConcurrentQueue<Exception>();
        var factory = new RpcSessionFactory(new TcpTransportFactory())
        {
            OnError = errors.Enqueue,
            OnConnectedAsync = async (session, _) =>
            {
                captured.SetResult(session);
                await selfDisposal.Task.WaitAsync(timeout.Token);
                await session.DisposeAsync().AsTask().WaitAsync(timeout.Token);
                selfReturned.SetResult();
                await release.Task.WaitAsync(timeout.Token);
            }
        };
        await using var listener = factory.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using var connection = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        RpcSession accepted = await captured.Task.WaitAsync(timeout.Token);
        Task? external = externalFirst ? accepted.DisposeAsync().AsTask() : null;
        selfDisposal.SetResult();
        await selfReturned.Task.WaitAsync(timeout.Token);
        external ??= accepted.DisposeAsync().AsTask();
        Assert.IsFalse(external.IsCompleted);
        Assert.IsFalse(accepted.Completion.IsCompleted);
        release.SetResult();
        await external.WaitAsync(timeout.Token);
        await accepted.Completion.WaitAsync(timeout.Token);
        await Assert.ThrowsAsync<IOException>(() => accepted.FirstReady);
        await listener.DisposeAsync();
        Assert.AreEqual(RpcSessionState.Closed, accepted.State);
        Assert.IsEmpty(errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-008")]
    public async Task DetachedInitializerWorkDoesNotRetainTheCallbackDisposalShortcut()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var trigger = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? detached = null;
        var transport = new ControlledConnection();
        var factory = new RpcSessionFactory
        {
            OnConnectedAsync = (session, _) =>
            {
                detached = Task.Run(async () =>
                {
                    await trigger.Task.WaitAsync(timeout.Token);
                    await session.DisposeAsync().AsTask().WaitAsync(timeout.Token);
                }, timeout.Token);
                return Task.CompletedTask;
            },
            ConfigureSession = session => session.OnRequestFlowAsync = async (_, token) =>
            {
                entered.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { cleanup.SetResult(); await release.Task.WaitAsync(timeout.Token); }
            }
        };
        var session = await factory.ConnectAsync(transport, timeout.Token);
        await EnqueueRequestAsync(transport, 1, timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        trigger.SetResult();
        await cleanup.Task.WaitAsync(timeout.Token);
        Assert.IsFalse(detached!.IsCompleted);
        release.SetResult();
        await detached.WaitAsync(timeout.Token);
        Assert.IsTrue(session.Completion.IsCompletedSuccessfully);
        await session.DisposeAsync();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    public async Task DisconnectCancelsInitialSendsWithoutCallerCancellationAndWaitsForTheirCleanup(bool cooperative)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var first = new PausedSendConnection(cooperative);
        var second = new ControlledConnection();
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new DelayClock();
        int dials = 0;
        var factory = new RpcSessionFactory
        {
            TimeProvider = clock,
            Reconnect = new RpcReconnectOptions
            {
                InitialDelay = TimeSpan.FromMilliseconds(100),
                MaxDelay = TimeSpan.FromMilliseconds(100)
            },
            OnConnectedAsync = (_, _) => { if (dials == 2) { connected.SetResult(); } return Task.CompletedTask; }
        };
        var session = await factory.ConnectAsync(_ =>
            ValueTask.FromResult<ITransportConnection>(++dials == 1 ? first : second), timeout.Token);
        Task<Message> request = session.Request("/blocked", "", "", [], default, [], CancellationToken.None);
        await first.Sending.Task.WaitAsync(timeout.Token);
        first.Signal.SetResult(new(TransportDisconnectReason.Failure, new IOException("disconnected")));
        await first.Canceled.Task.WaitAsync(timeout.Token);
        Assert.IsFalse(request.IsCompleted);
        Assert.IsFalse(clock.Timers.Reader.TryRead(out _));
        Assert.AreEqual(1, dials);
        first.Release.SetResult();
        if (cooperative)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => request);
        }
        else
        {
            await Assert.ThrowsExactlyAsync<IOException>(() => request);
        }
        (await clock.Timers.Reader.ReadAsync(timeout.Token)).Fire();
        await connected.Task.WaitAsync(timeout.Token);
        await WaitReady(session, timeout.Token);
        Assert.AreEqual(2, dials);
        await session.DisposeAsync();
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task UnsentInitialCallerCancellationReleasesCapacityWithoutDisconnecting()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource();
        var transport = new PausedSendConnection(cooperative: true, unsent: true);
        var factory = new RpcSessionFactory { Options = new RpcOptions { MaxInFlightRequests = 1 } };
        var session = await factory.ConnectAsync(transport, timeout.Token);
        Task<Message> request = session.Request("/unsent", "", "", [], default, [], cancellation.Token);
        await transport.Sending.Task.WaitAsync(timeout.Token);
        cancellation.Cancel();
        await transport.Canceled.Task.WaitAsync(timeout.Token);
        transport.Release.SetResult();
        TransportSendCanceledException canceled = await Assert.ThrowsExactlyAsync<TransportSendCanceledException>(() => request);
        Assert.AreEqual(cancellation.Token, canceled.CancellationToken);
        Assert.AreEqual(RpcSessionState.Ready, session.State);
        Assert.IsFalse(session.Completion.IsCompleted);
        RpcRequestFlow fresh = await session.StartRequestAsync("/fresh", "", "", [], default, [], null, cancellationToken: timeout.Token);
        await session.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => fresh.Response);
    }

    private static async Task EnqueueRequestAsync(ControlledConnection transport, uint id, CancellationToken token)
    {
        using var frame = new MemoryStream();
        var writer = new MessageWriter(frame, new RpcOptions().MessageLimits);
        await writer.WriteHeaderAsync(new(MessageType.Request, id, 0, 0, "", "/work", "", [], []), token);
        writer.Complete();
        Assert.IsTrue(transport.Frames.Writer.TryWrite(frame.ToArray()));
    }

    private static async Task WaitReady(RpcSession session, CancellationToken token)
    {
        while (session.State != RpcSessionState.Ready)
        {
            await Task.Delay(1, token);
        }
    }

    private sealed class CountingProvider : ITransportFactory
    {
        public int Calls { get; private set; }
        public bool SupportsUri(Uri endpoint) => endpoint.Scheme == "test";
        public ValueTask<ITransportConnection> ConnectAsync(Uri endpoint, int maxFrameBytes, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult<ITransportConnection>(new ControlledConnection());
        }
        public ITransportListener Listen(Uri endpoint, int maxFrameBytes) => throw new NotSupportedException();
    }

    private class ControlledConnection : ITransportConnection
    {
        public Channel<ReadOnlyMemory<byte>> Frames { get; } = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        public int Sends { get; private set; }
        public int Reads { get; private set; }
        public int Disposals { get; private set; }
        public bool FailSend { get; init; }
        public Action? OnDispose { get; init; }
        public void End() => Frames.Writer.TryComplete();
        public virtual async ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken)
        {
            Reads++;
            if (await Frames.Reader.WaitToReadAsync(cancellationToken))
            {
                return await Frames.Reader.ReadAsync(cancellationToken);
            }
            return null;
        }
        public virtual ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            Sends++;
            if (FailSend) { throw new IOException("send"); }
            return ValueTask.CompletedTask;
        }
        public virtual ValueTask DisposeAsync()
        {
            if (Disposals == 0)
            {
                Disposals++;
                OnDispose?.Invoke();
                End();
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SignalingConnection : ControlledConnection, ITransportDisconnectSource
    {
        public TaskCompletionSource<TransportDisconnect> Signal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<TransportDisconnect> Disconnected => Signal.Task;
    }

    private sealed class DrainingConnection : ControlledConnection, ITransportDisconnectSource
    {
        public required Exception CleanupError { get; init; }
        public Exception? WriteError { get; init; }
        public TaskCompletionSource<TransportDisconnect> Signal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<TransportDisconnect> Disconnected => Signal.Task;
        public TaskCompletionSource Draining { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            if (WriteError is not null) { throw WriteError; }
            return base.SendAsync(frame, cancellationToken);
        }
        public override async ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken)
        {
            try { return await base.ReceiveAsync(cancellationToken); }
            finally
            {
                Draining.TrySetResult();
                await Release.Task;
                throw CleanupError;
            }
        }
    }

    private sealed class FailingWriteInlineEofStream(byte[] input, Exception error, bool peerClosesFirst) : Stream
    {
        private readonly TaskCompletionSource<int> eof = new();
        private int offset;
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (offset == input.Length) { return new(eof.Task); }
            int count = Math.Min(buffer.Length, input.Length - offset);
            input.AsMemory(offset, count).CopyTo(buffer);
            offset += count;
            return ValueTask.FromResult(count);
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (peerClosesFirst) { eof.TrySetResult(0); }
            return ValueTask.FromException(error);
        }
        public override ValueTask DisposeAsync()
        {
            eof.TrySetResult(0);
            return ValueTask.CompletedTask;
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class LateSendFailureConnection(Exception error) : ControlledConnection
    {
        public TaskCompletionSource Sending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            Sending.SetResult();
            await Release.Task;
            throw error;
        }
    }

    private sealed class EarlyWriteFailureConnection(IOException error) : ControlledConnection
    {
        public TaskCompletionSource EofObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) => throw error;
        public override async ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken)
        {
            ReadOnlyMemory<byte>? frame = await base.ReceiveAsync(cancellationToken);
            if (frame is null) { EofObserved.TrySetResult(); }
            return frame;
        }
        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            await EofObserved.Task;
        }
    }

    private sealed class PausedSendConnection(bool cooperative, bool unsent = false, int blockedWrite = 1) : ControlledConnection, ITransportDisconnectSource
    {
        private int writes;
        public TaskCompletionSource<TransportDisconnect> Signal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<TransportDisconnect> Disconnected => Signal.Task;
        public TaskCompletionSource Sending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref writes) != blockedWrite)
            {
                await base.SendAsync(frame, cancellationToken);
                return;
            }
            using CancellationTokenRegistration registration = cancellationToken.Register(() => Canceled.TrySetResult());
            Sending.SetResult();
            try
            {
                if (cooperative) { await Task.Delay(Timeout.Infinite, cancellationToken); }
                else { await Release.Task; }
            }
            catch (OperationCanceledException error) when (unsent)
            {
                throw new TransportSendCanceledException(error, cancellationToken);
            }
            finally
            {
                await Release.Task;
            }
        }
    }

    private sealed class SingleListener(ITransportConnection connection) : ITransportListener
    {
        public Uri Endpoint { get; } = new("test://listener/");
        public ValueTask<ITransportConnection> AcceptAsync(CancellationToken cancellationToken) => ValueTask.FromResult(connection);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class DelayClock : TimeProvider
    {
        private long timestamp = 1;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Volatile.Read(ref timestamp);
        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref timestamp, elapsed.Ticks);
        public Channel<Timer> Timers { get; } = Channel.CreateUnbounded<Timer>();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(callback, state, dueTime);
            Timers.Writer.TryWrite(timer);
            return timer;
        }
        public sealed class Timer(TimerCallback callback, object? state, TimeSpan due) : ITimer
        {
            public TimeSpan Due { get; } = due;
            private bool disposed;
            public void Fire() { if (!disposed) { callback(state); } }
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    public TestContext? TestContext { get; set; }
}
