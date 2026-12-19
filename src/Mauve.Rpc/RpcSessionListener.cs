using Mauve.Rpc.Transport;

namespace Mauve.Rpc;

/// <summary>Owns a listener and its accepted sessions. Run once and await shutdown.</summary>
public sealed class RpcSessionListener : IAsyncDisposable
{
    private readonly ITransportListener listener;
    private readonly RpcOptions options;
    private readonly IArgumentSerializer? serializer;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Lock sync = new();
    private Task? running;
    private Task? stopping;
    private Task? disposal;

    public RpcSessionListener(ITransportListener listener, RpcOptions? options = null, IArgumentSerializer? serializer = null)
    {
        ArgumentNullException.ThrowIfNull(listener);
        this.options = options ?? new RpcOptions();
        this.options.Validate();
        this.listener = listener;
        this.serializer = serializer;
    }

    public Func<RpcSession, CancellationToken, Task>? OnSessionAsync { get; set; }
    public Action<RpcSession>? ConfigureSession { get; set; }
    public Uri Endpoint => listener.Endpoint;
    public Task Completion => running ?? throw new InvalidOperationException("The listener has not started.");

    /// <summary>Required observer for safe reporting of handler and session failures.</summary>
    /// <remarks>Throwing from this observer faults server execution rather than discarding errors.</remarks>
    public Action<Exception>? OnError { get; set; }

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        if (OnSessionAsync is null || OnError is null)
        {
            throw new InvalidOperationException("Configure OnSessionAsync and OnError before starting the server.");
        }

        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposal is not null, this);
            if (running is not null)
            {
                throw new InvalidOperationException("The RPC server can be run only once.");
            }

            running = RunCoreAsync(cancellationToken);
            return running;
        }
    }

    private async Task RunCoreAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        var sessions = new List<Task>();
        Task<ITransportConnection>? accepting = null;
        try
        {
            while (true)
            {
                linked.Token.ThrowIfCancellationRequested();
                foreach (Task completed in sessions.Where(task => task.IsCompleted).ToArray())
                {
                    await completed.ConfigureAwait(false);
                    sessions.Remove(completed);
                }

                accepting ??= listener.AcceptAsync(linked.Token).AsTask();
                if (sessions.Count != 0)
                {
                    Task ready = await Task.WhenAny(sessions.Append(accepting)).ConfigureAwait(false);
                    if (ready != accepting)
                    {
                        await ready.ConfigureAwait(false);
                        sessions.Remove(ready);
                        continue;
                    }
                }

                Task<ITransportConnection> accepted = accepting;
                accepting = null;
                ITransportConnection connection = await accepted.ConfigureAwait(false);
                bool transferred = false;
                try
                {
                    if (sessions.Count >= options.MaxSessions)
                    {
                        OnError!(new InvalidOperationException("The RPC session limit has been reached."));
                        continue;
                    }

                    sessions.Add(RunSessionAsync(connection, linked.Token));
                    transferred = true;
                }
                finally
                {
                    if (!transferred)
                    {
                        await connection.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // Cancellation is the normal lifetime boundary, not a successful RPC response.
        }
        finally
        {
            await linked.CancelAsync().ConfigureAwait(false);
            try
            {
                if (accepting is not null)
                {
                    try
                    {
                        await using ITransportConnection unclaimed = await accepting.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (linked.IsCancellationRequested)
                    {
                    }
                }
            }
            finally
            {
                await listener.DisposeAsync().ConfigureAwait(false);
                await Task.WhenAll(sessions).ConfigureAwait(false);
            }
        }
    }

    private async Task RunSessionAsync(ITransportConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await using var session = new RpcSession(connection, null, options, serializer, null, OnSessionAsync)
            {
                OnError = error => OnError!(error)
            };
            session.Configure(ConfigureSession);
            using CancellationTokenRegistration stop = cancellationToken.Register(session.Stop);
            session.Start();
            await session.Completion.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            OnError!(error);
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (sync)
        {
            return new ValueTask(disposal ??= DisposeCoreAsync(running));
        }
    }

    private async Task DisposeCoreAsync(Task? run)
    {
        try
        {
            await (stopping ??= lifetime.CancelAsync()).ConfigureAwait(false);
            if (run is null)
            {
                await listener.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                await run.ConfigureAwait(false);
            }
        }
        finally
        {
            lifetime.Dispose();
        }
    }
}
