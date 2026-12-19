using System.Buffers.Binary;
using System.Net.Sockets;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;
using Mauve.Rpc.Transport.Unix;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Tests;

[TestClass]
public sealed class TransportTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-004")]
    public async Task CloseSignalRetainsObservedEofAndFramingErrorInsteadOfLaterDisposal()
    {
        await using var eof = new StreamTransportConnection(new FragmentedStream([]));
        Assert.IsNull(await eof.ReceiveAsync(TestContext.CancellationToken));
        await eof.DisposeAsync();
        Assert.AreEqual(TransportDisconnectReason.PeerClosed, (await eof.Disconnected).Reason);
        await using var malformed = new StreamTransportConnection(new FragmentedStream([0, 0, 0, 0]));
        Exception error = await Assert.ThrowsExactlyAsync<FormatException>(() => malformed.ReceiveAsync(TestContext.CancellationToken).AsTask());
        TransportDisconnect close = await malformed.Disconnected;
        Assert.AreEqual(TransportDisconnectReason.Failure, close.Reason);
        Assert.AreSame(error, close.Error);
    }
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-001")]
    public async Task FramingHandlesFragmentationCoalescingAndExactLimit()
    {
        using var stream = new FragmentedStream([3, 0, 0, 0, 10, 11, 12, 1, 0, 0, 0, 20]);
        await using var connection = new StreamTransportConnection(stream, 3);
        Assert.AreSequenceEqual(new byte[] { 10, 11, 12 }, (await connection.ReceiveAsync(TestContext.CancellationToken))!.Value.ToArray());
        Assert.AreSequenceEqual(new byte[] { 20 }, (await connection.ReceiveAsync(TestContext.CancellationToken))!.Value.ToArray());
        Assert.IsNull(await connection.ReceiveAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-001")]
    public async Task RejectsTruncatedAndOversizedFramesBeforeReadingContent()
    {
        foreach (byte[] bytes in new byte[][] { [1, 0], [2, 0, 0, 0, 1] })
        {
            await using var connection = new StreamTransportConnection(new FragmentedStream(bytes), 8);
            await Assert.ThrowsExactlyAsync<EndOfStreamException>(async () => await connection.ReceiveAsync(TestContext.CancellationToken));
        }

        foreach (byte[] bytes in new byte[][] { [0, 0, 0, 0], [9, 0, 0, 0], [255, 255, 255, 255] })
        {
            await using var connection = new StreamTransportConnection(new FragmentedStream(bytes), 8);
            await Assert.ThrowsExactlyAsync<FormatException>(async () => await connection.ReceiveAsync(TestContext.CancellationToken));
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-001")]
    public async Task ConcurrentWritesHaveIndependentLittleEndianPrefixes()
    {
        using var stream = new FragmentedStream([]);
        await using var connection = new StreamTransportConnection(stream, 4);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            connection.SendAsync(new byte[] { (byte)i }, TestContext.CancellationToken).AsTask()));
        byte[] bytes = stream.Output.ToArray();
        Assert.HasCount(100, bytes);
        for (int i = 0; i < 20; i++)
        {
            Assert.AreEqual(1u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 5, 4)));
        }

        Assert.HasCount(20, Enumerable.Range(0, 20).Select(i => bytes[i * 5 + 4]).Distinct());
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(async () =>
            await connection.SendAsync(new byte[5], TestContext.CancellationToken));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await connection.SendAsync(new byte[] { 1 }, canceled.Token));
        await connection.SendAsync(new byte[4], TestContext.CancellationToken);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-002")]
    public async Task TcpUsesActualBoundEndpointAndCancellation()
    {
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"), 16);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await using ITransportConnection client = await TcpTransport.ConnectAsync(listener.Endpoint, 16, timeout.Token);
        await using ITransportConnection server = await listener.AcceptAsync(timeout.Token);
        await client.SendAsync(new byte[] { 1, 2 }, timeout.Token);
        Assert.AreSequenceEqual(new byte[] { 1, 2 }, (await server.ReceiveAsync(timeout.Token))!.Value.ToArray());
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await listener.AcceptAsync(canceled.Token));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-003")]
    public async Task UnixNeverRemovesExistingOrReplacementPaths()
    {
        if (!Socket.OSSupportsUnixDomainSockets)
        {
            Assert.Inconclusive("Unix-domain sockets are not supported.");
        }

        string path = Path.Combine(Path.GetTempPath(), $"rpc-{Guid.NewGuid():N}.sock");
        var uri = new Uri($"unix://{path}");
        try
        {
            await File.WriteAllTextAsync(path, "existing", TestContext.CancellationToken);
            Assert.ThrowsExactly<SocketException>(() => UnixTransport.Listen(uri));
            Assert.AreEqual("existing", await File.ReadAllTextAsync(path, TestContext.CancellationToken));
            File.Delete(path);
            ITransportListener listener = UnixTransport.Listen(uri);
            await using (listener)
            {
                await using ITransportConnection client = await UnixTransport.ConnectAsync(uri, cancellationToken: TestContext.CancellationToken);
                await using ITransportConnection server = await listener.AcceptAsync(TestContext.CancellationToken);
                await client.SendAsync(new byte[] { 7 }, TestContext.CancellationToken);
                Assert.AreSequenceEqual(new byte[] { 7 }, (await server.ReceiveAsync(TestContext.CancellationToken))!.Value.ToArray());
                File.Delete(path);
                await File.WriteAllTextAsync(path, "replacement", TestContext.CancellationToken);
            }

            Assert.AreEqual("replacement", await File.ReadAllTextAsync(path, TestContext.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-002")]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-003")]
    public void InvalidEndpointsFailBeforeSocketOperations()
    {
        foreach (string value in new[] { "tcp://localhost:42/", "tcp://127.0.0.1:42/target", "tcp://a:b@127.0.0.1:42/", "tcp://127.0.0.1:0/" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => TransportEndpoints.Tcp(new Uri(value), listening: false));
        }

        foreach (string value in new[] { "unix://host/path.sock", "unix:///path.sock?q=1", "unix:///%00.sock" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => TransportEndpoints.Unix(new Uri(value)));
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-001")]
    public async Task PartialWriteFailureClosesTheFramedConnection()
    {
        using var stream = new FragmentedStream([], failWrite: true);
        await using var connection = new StreamTransportConnection(stream);
        await Assert.ThrowsExactlyAsync<IOException>(async () => await connection.SendAsync(new byte[] { 1 }, TestContext.CancellationToken));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () =>
            await connection.SendAsync(new byte[] { 2 }, TestContext.CancellationToken));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-001")]
    [TestProperty("Requirement", "FEAT-0004/FEAT-0004-004")]
    public async Task ConcurrentDisposalCallersAwaitTheSameDelayedCleanupOutcome(bool failure)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var error = new IOException("stream disposal");
        using var stream = new DelayedDisposalStream(failure ? error : null);
        var transport = new StreamTransportConnection(stream);
        Task first = transport.DisposeAsync().AsTask();
        await stream.Entered.Task.WaitAsync(timeout.Token);
        Assert.AreEqual(TransportDisconnectReason.Disposed, (await transport.Disconnected.WaitAsync(timeout.Token)).Reason);
        Task second = transport.DisposeAsync().AsTask();
        Assert.IsFalse(first.IsCompleted);
        Assert.IsFalse(second.IsCompleted);
        stream.Release.SetResult();
        if (failure)
        {
            Assert.AreSame(error, await Assert.ThrowsExactlyAsync<IOException>(() => first));
            Assert.AreSame(error, await Assert.ThrowsExactlyAsync<IOException>(() => second));
            Assert.AreSame(error, await Assert.ThrowsExactlyAsync<IOException>(() => transport.DisposeAsync().AsTask()));
        }
        else
        {
            await Task.WhenAll(first, second).WaitAsync(timeout.Token);
            await transport.DisposeAsync();
        }
        Assert.AreEqual(1, stream.Disposals);
    }

    private sealed class DelayedDisposalStream(Exception? error) : MemoryStream
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Disposals { get; private set; }
        public override async ValueTask DisposeAsync()
        {
            Disposals++;
            Entered.TrySetResult();
            await Release.Task;
            if (error is not null) { throw error; }
            await base.DisposeAsync();
        }
    }

    private sealed class FragmentedStream(byte[] input, bool failWrite = false) : Stream
    {
        private int position;
        internal MemoryStream Output { get; } = new();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Output.Write(buffer, offset, count);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (failWrite)
            {
                Output.WriteByte(buffer.Span[0]);
                throw new IOException("Injected partial write failure.");
            }

            await Output.WriteAsync(buffer, cancellationToken);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(Math.Min(buffer.Length, 1), input.Length - position);
            input.AsMemory(position, count).CopyTo(buffer);
            position += count;
            return ValueTask.FromResult(count);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    public TestContext TestContext { get; set; }
}
