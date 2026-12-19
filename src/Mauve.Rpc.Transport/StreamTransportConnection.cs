using System.Buffers.Binary;

namespace Mauve.Rpc.Transport;

/// <summary>Owns a stream framed by uint32 little-endian lengths excluding the prefix.</summary>
/// <remarks>
/// Received frames own their arrays and remain valid after disposal. One reader is permitted.
/// A failed read or started write closes the connection because framing can no longer be trusted.
/// </remarks>
public sealed class StreamTransportConnection : ITransportConnection, ITransportDisconnectSource
{
    private readonly Stream stream;
    private readonly int maxFrameBytes;
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly Lock disposalSync = new();
    private int disposed;
    private Task? disposal;
    private readonly TaskCompletionSource<TransportDisconnect> disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<TransportDisconnect> Disconnected => disconnected.Task;

    public StreamTransportConnection(Stream stream, int maxFrameBytes = 16 * 1024 * 1024)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFrameBytes);
        if (!stream.CanRead || !stream.CanWrite)
        {
            throw new ArgumentException("The transport requires a duplex stream.", nameof(stream));
        }

        this.stream = stream;
        this.maxFrameBytes = maxFrameBytes;
    }

    public async ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        bool succeeded = false;
        try
        {
            byte[] prefix = new byte[4];
            int first = await stream.ReadAsync(prefix.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (first == 0)
            {
                disconnected.TrySetResult(new(TransportDisconnectReason.PeerClosed));
                succeeded = true;
                return null;
            }

            await stream.ReadExactlyAsync(prefix.AsMemory(1), cancellationToken).ConfigureAwait(false);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
            if (size == 0 || size > maxFrameBytes)
            {
                throw new FormatException("Transport frame length is zero or exceeds the configured limit.");
            }

            byte[] frame = new byte[(int)size];
            await stream.ReadExactlyAsync(frame, cancellationToken).ConfigureAwait(false);
            succeeded = true;
            return frame;
        }
        catch (Exception error)
        {
            disconnected.TrySetResult(new(TransportDisconnectReason.Failure, error));
            throw;
        }
        finally
        {
            if (!succeeded)
            {
                await DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
    {
        if (frame.IsEmpty || frame.Length > maxFrameBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(frame), "Frame length must be positive and within the configured limit.");
        }

        try
        {
            await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            throw new TransportSendCanceledException(error, cancellationToken);
        }

        bool started = false;
        bool succeeded = false;
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            cancellationToken.ThrowIfCancellationRequested();
            byte[] prefix = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(prefix, (uint)frame.Length);
            started = true;
            await stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            succeeded = true;
        }
        catch (OperationCanceledException error) when (!started && cancellationToken.IsCancellationRequested)
        {
            throw new TransportSendCanceledException(error, cancellationToken);
        }
        catch (Exception error)
        {
            disconnected.TrySetResult(new(TransportDisconnectReason.Failure, error));
            throw;
        }
        finally
        {
            try
            {
                if (started && !succeeded)
                {
                    await DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                writeGate.Release();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        TaskCompletionSource? owner = null;
        Task completion;
        lock (disposalSync)
        {
            if (disposal is null)
            {
                owner = new(TaskCreationOptions.RunContinuationsAsynchronously);
                disposal = owner.Task;
                Volatile.Write(ref disposed, 1);
                disconnected.TrySetResult(new(TransportDisconnectReason.Disposed));
            }
            completion = disposal;
        }
        if (owner is not null)
        {
            _ = DisposeStreamAsync(owner);
        }
        return new(completion);
    }

    private async Task DisposeStreamAsync(TaskCompletionSource completion)
    {
        try
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
    }
}
