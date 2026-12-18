using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Mauve.Rpc.Bindings;

/// <summary>Creates deferred receiver-side operations for generated dispatch.</summary>
public static class RpcCall
{
    public static RpcCall<TResult, TProgress> Run<TResult, TProgress>(
        Func<RpcCallContext<TProgress>, Task<TResult>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return new RpcCall<TResult, TProgress>(operation);
    }
}

/// <summary>A connection-scoped call. Tokens stop local waits; CancelAsync requests remote cancellation.</summary>
/// <remarks>Consume progress concurrently with Completion. Disposal does not cancel remote work.</remarks>
public sealed class RpcCall<TResult, TProgress> : IAsyncDisposable
{
    private readonly Func<RpcCallContext<TProgress>, Task<TResult>>? operation;
    private readonly Channel<TProgress>? progress;
    private readonly TaskCompletionSource<TResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private RpcRequestFlow? flow;
    private int used;
    private int disposed;
    private int enumerated;

    internal RpcCall(Func<RpcCallContext<TProgress>, Task<TResult>> operation) => this.operation = operation;

    internal RpcCall(int capacity)
    {
        progress = Channel.CreateBounded<TProgress>(new BoundedChannelOptions(capacity)
        {
            SingleReader = false,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });
    }

    public Task<TResult> Completion => progress is not null ? completion.Task :
        throw new InvalidOperationException("A deferred receiver operation has no outgoing completion.");

    public IAsyncEnumerable<TProgress> Progress => progress is not null ? ReadProgressAsync() :
        throw new InvalidOperationException("A deferred receiver operation has no outgoing progress.");

    public long DroppedNotifications => (flow ??
        throw new InvalidOperationException("The outgoing call has not started.")).DroppedNotifications;

    public Task<RpcCancelResult> CancelAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        return (flow ?? throw new InvalidOperationException("The outgoing call has not started."))
            .CancelAsync(ReadOnlyMemory<byte>.Empty, [], cancellationToken);
    }

    private async IAsyncEnumerable<TProgress> ReadProgressAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref enumerated, 1) != 0)
        {
            throw new InvalidOperationException("Typed RPC progress permits only one consumer.");
        }

        await foreach (TProgress item in progress!.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    internal void Deliver(TProgress value)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        if (!progress!.Writer.TryWrite(value) && Volatile.Read(ref disposed) == 0)
        {
            throw new InvalidOperationException("The typed RPC progress queue limit has been reached.");
        }
    }

    internal void Attach(RpcRequestFlow requestFlow, Func<RpcCborReader, TResult> read, int maxBytes)
    {
        flow = requestFlow;
        _ = CompleteAsync(read, maxBytes);
    }

    private async Task CompleteAsync(Func<RpcCborReader, TResult> read, int maxBytes)
    {
        try
        {
            Protocol.Message response = await flow!.Response.ConfigureAwait(false);
            RpcGenerated.EnsureSuccess(response);
            RpcCborReader reader = RpcGenerated.Read(response, maxBytes);
            TResult result = read(reader);
            reader.Complete();
            completion.TrySetResult(result);
            progress!.Writer.TryComplete();
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
            _ = completion.Task.Exception;
            progress!.Writer.TryComplete(error);
        }
    }

    internal async Task<TResult> ExecuteAsync(RpcCallContext<TProgress> context)
    {
        if (operation is null || Interlocked.Exchange(ref used, 1) != 0 || Volatile.Read(ref disposed) != 0)
        {
            throw new InvalidOperationException("RPC operation definitions must be local, undisposed and used exactly once.");
        }

        return await operation(context).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0 && progress is not null)
        {
            var error = new ObjectDisposedException(nameof(RpcCall<TResult, TProgress>));
            completion.TrySetException(error);
            _ = completion.Task.Exception;
            progress.Writer.TryComplete(error);
            while (progress.Reader.TryRead(out _))
            {
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>Receiver-side progress reporting and cooperative request cancellation.</summary>
public sealed class RpcCallContext<TProgress>
{
    private readonly Func<TProgress, CancellationToken, Task> report;
    private int completed;

    internal RpcCallContext(Func<TProgress, CancellationToken, Task> report, CancellationToken cancellationToken)
    {
        this.report = report;
        CancellationToken = cancellationToken;
    }

    public CancellationToken CancellationToken { get; }

    public async Task ReportAsync(TProgress value, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref completed) != 0)
        {
            throw new InvalidOperationException("The RPC operation has already completed.");
        }

        CancellationToken.ThrowIfCancellationRequested();
        if (!cancellationToken.CanBeCanceled)
        {
            await report(value, CancellationToken).ConfigureAwait(false);
        }
        else
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken, cancellationToken);
            await report(value, linked.Token).ConfigureAwait(false);
        }
    }

    internal void Complete() => Volatile.Write(ref completed, 1);
}
