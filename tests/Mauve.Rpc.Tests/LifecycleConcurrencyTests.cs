using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Tests;

[TestClass]
public sealed class LifecycleConcurrencyTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task DisconnectCancelsInitializationAndReleasesSessionCapacityAfterCleanup()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var entered = NewSignal();
        var cleanupStarted = NewSignal();
        var finishCleanup = NewSignal();
        var cleaned = NewSignal();
        var errors = new ConcurrentQueue<Exception>();
        int count = 0;
        await using var server = new RpcSessionListener(listener, new RpcOptions { MaxSessions = 1 })
        {
            OnError = errors.Enqueue,
            OnSessionAsync = async (session, token) =>
            {
                if (Interlocked.Increment(ref count) == 1)
                {
                    entered.SetResult();
                    try
                    {
                        await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
                    }
                    finally
                    {
                        cleanupStarted.SetResult();
                        await finishCleanup.Task.WaitAsync(timeout.Token);
                        cleaned.SetResult();
                    }
                }
                else
                {
                    session.OnRequestFlowAsync = (flow, ct) => flow.RespondAsync(200, [], [], ct);
                }
            }
        };
        Task run = server.RunAsync(timeout.Token);
        ITransportConnection first = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        await first.DisposeAsync();
        await cleanupStarted.Task.WaitAsync(timeout.Token);
        await using (ITransportConnection excess = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token))
        {
            Assert.IsNull(await excess.ReceiveAsync(timeout.Token));
        }

        finishCleanup.SetResult();
        await cleaned.Task.WaitAsync(timeout.Token);
        // Wait until the session task has actually released its capacity, not just its callback.
        while (true)
        {
            var next = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: timeout.Token));
            bool succeeded = false;
            try
            {
                Message response = await Request(next, "/ok", timeout.Token);
                Assert.AreEqual((ushort)200, response.StatusCode);
                succeeded = true;
            }
            catch (Exception error) when (!timeout.IsCancellationRequested && error is IOException or ObjectDisposedException)
            {
            }
            finally
            {
                try
                {
                    await next.DisposeAsync();
                }
                catch (Exception error) when (!succeeded && error is IOException or ObjectDisposedException)
                {
                }
            }

            if (succeeded)
            {
                break;
            }
        }

        await timeout.CancelAsync();
        await run;
        Assert.IsNotEmpty(errors);
        Assert.IsTrue(errors.All(error => error is InvalidOperationException));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-001")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task CancelingQueuedWritePreservesOtherRequestsAndConnection()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using var server = new RpcSessionListener(listener)
        {
            OnError = error => Assert.Fail(error.Message),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = (flow, ct) => flow.RespondAsync(200, [], [], ct);
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(timeout.Token);
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback, listener.Endpoint.Port, timeout.Token);
        var stream = new PausedWriteStream(new NetworkStream(socket, ownsSocket: true));
        await using (var client = new RpcSession(new StreamTransportConnection(stream), new RpcOptions { MaxInFlightRequests = 2 }))
        {
            Task<Message> first = Request(client, "/first", timeout.Token);
            await stream.Started.Task.WaitAsync(timeout.Token);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            Task<Message> queued = Request(client, "/queued", cancel.Token);
            await cancel.CancelAsync();
            await Assert.ThrowsExactlyAsync<TransportSendCanceledException>(() => queued);
            stream.Release.SetResult();
            Assert.AreEqual((ushort)200, (await first.WaitAsync(timeout.Token)).StatusCode);
            Assert.AreEqual((ushort)200, (await Request(client, "/after", timeout.Token)).StatusCode);
        }

        await timeout.CancelAsync();
        await run;
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-001")]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task CancelingStartedWriteClosesSession()
    {
        using var timeout = Timeout();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback, listener.Endpoint.Port, timeout.Token);
        await using ITransportConnection peer = await listener.AcceptAsync(timeout.Token);
        var stream = new PausedWriteStream(new NetworkStream(socket, ownsSocket: true));
        var client = new RpcSession(new StreamTransportConnection(stream));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        Task<Message> request = Request(client, "/started", cancel.Token);
        await stream.Started.Task.WaitAsync(timeout.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => request);
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.Completion);
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await client.DisposeAsync());
        Assert.IsNull(await peer.ReceiveAsync(timeout.Token));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-003")]
    public async Task DisposingRunningServerDoesNotDisposeListenerDuringAccept()
    {
        using var timeout = Timeout();
        var listener = new DelayedAcceptListener();
        var server = new RpcSessionListener(listener)
        {
            OnError = error => Assert.Fail(error.Message),
            OnSessionAsync = (_, _) => Task.CompletedTask
        };
        Task run = server.RunAsync(timeout.Token);
        await listener.Accepting.Task.WaitAsync(timeout.Token);
        Task dispose = server.DisposeAsync().AsTask();
        await listener.Canceled.Task.WaitAsync(timeout.Token);
        listener.Release.SetResult();
        await dispose.WaitAsync(timeout.Token);
        await run;
        await server.DisposeAsync();
        Assert.AreEqual(1, listener.DisposeCount);
    }

    private static Task<Message> Request(RpcSession session, string target, CancellationToken token) =>
        session.Request(target, "", "", [], ReadOnlyMemory<byte>.Empty, [], token);

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private CancellationTokenSource Timeout()
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        source.CancelAfter(TimeSpan.FromSeconds(15));
        return source;
    }

    private sealed class DelayedAcceptListener : ITransportListener
    {
        internal TaskCompletionSource Accepting { get; } = NewSignal();
        internal TaskCompletionSource Canceled { get; } = NewSignal();
        internal TaskCompletionSource Release { get; } = NewSignal();
        internal int DisposeCount { get; private set; }
        public Uri Endpoint => new("tcp://127.0.0.1:1/");

        public async ValueTask<ITransportConnection> AcceptAsync(CancellationToken cancellationToken)
        {
            Accepting.TrySetResult();
            using CancellationTokenRegistration registration = cancellationToken.Register(() => Canceled.TrySetResult());
            await Release.Task;
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The test expects a canceled accept.");
        }

        public ValueTask DisposeAsync()
        {
            if (!Release.Task.IsCompleted)
            {
                throw new InvalidOperationException("Listener disposed while accept was still running.");
            }

            DisposeCount++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class PausedWriteStream(Stream inner) : Stream
    {
        private int writes;
        internal TaskCompletionSource Started { get; } = NewSignal();
        internal TaskCompletionSource Release { get; } = NewSignal();
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // Isolate write cancellation from a concurrent EOF caused by closing the socket.
            await Release.Task.WaitAsync(cancellationToken);
            return await inner.ReadAsync(buffer, cancellationToken);
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref writes) == 1)
            {
                Started.SetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }

            await inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override void Flush() => inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            GC.SuppressFinalize(this);
        }
    }

    public TestContext TestContext { get; set; }
}
