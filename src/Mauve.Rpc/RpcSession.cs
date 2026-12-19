using System.Net.Sockets;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;

namespace Mauve.Rpc;

public delegate ValueTask<ITransportConnection> RpcConnector(CancellationToken cancellationToken);

/// <summary>A bidirectional relationship. Each connection has isolated flows and interface references.</summary>
public class RpcSession : IAsyncDisposable
{
    private static readonly AsyncLocal<InitializationScope?> activeInitialization = new();
    private readonly RpcOptions options;
    private readonly IArgumentSerializer? serializer;
    private readonly RpcConnector? connector;
    private readonly ITransportConnection? supplied;
    private readonly RpcReconnectOptions? reconnect;
    private readonly Func<RpcSession, CancellationToken, Task>? setup;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TaskCompletionSource firstReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock sync = new();
    private RpcSessionConnection? current;
    private bool started;
    private Task? disposal;
    private Task? stopping;
    private readonly bool bound;
    private readonly TimeProvider timeProvider;
    private int state;
    private RpcRequestFlowHandlerAsync? onRequest;
    private Func<Message, Message, RpcRespondAsync, CancellationToken, Task>? onCancel;
    private Action<Exception>? onError;
    private volatile bool localStopping;
    private Exception? configurationError;
    private bool configuring;

    /// <summary>Takes ownership and starts a one-shot session immediately.</summary>
    public RpcSession(ITransportConnection connection, RpcOptions? options = null,
        IArgumentSerializer? serializer = null, RpcRequestFlowHandlerAsync? onRequestFlowAsync = null,
        Action<Exception>? onError = null,
        Func<Message, Message, RpcRespondAsync, CancellationToken, Task>? onCancelAsync = null)
        : this(connection ?? throw new ArgumentNullException(nameof(connection)), null, options ?? new(), serializer, null, null)
    {
        OnRequestFlowAsync = onRequestFlowAsync;
        OnError = onError;
        OnCancelAsync = onCancelAsync;
        Start();
    }

    internal RpcSession(ITransportConnection? connection, RpcConnector? connector, RpcOptions options,
        IArgumentSerializer? serializer, RpcReconnectOptions? reconnect,
        Func<RpcSession, CancellationToken, Task>? setup, TimeProvider? timeProvider = null)
    {
        this.options = options;
        options.Validate();
        this.serializer = serializer;
        supplied = connection;
        this.connector = connector;
        this.reconnect = connector is null ? null : reconnect;
        this.setup = setup;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    private RpcSession(RpcSessionConnection connection)
    {
        current = connection;
        options = connection.Options;
        bound = true;
        timeProvider = TimeProvider.System;
    }

    public RpcRequestFlowHandlerAsync? OnRequestFlowAsync
    {
        get => onRequest;
        set
        {
            lock (sync)
            {
                onRequest = value;
                if (current is not null)
                {
                    current.OnRequestFlowAsync = value;
                }
            }
        }
    }
    public Func<Message, Message, RpcRespondAsync, CancellationToken, Task>? OnCancelAsync
    {
        get => onCancel;
        set
        {
            lock (sync)
            {
                onCancel = value;
                if (current is not null)
                {
                    current.OnCancelAsync = value;
                }
            }
        }
    }
    public Action<Exception>? OnError
    {
        get => onError;
        set
        {
            lock (sync)
            {
                onError = value;
                if (current is not null)
                {
                    current.OnError = value;
                }
            }
        }
    }
    public RpcSessionState State => bound ? (Current.LifetimeToken.IsCancellationRequested ?
        RpcSessionState.Closed : RpcSessionState.Ready) : (RpcSessionState)Volatile.Read(ref state);
    public Task FirstReady => bound ? Task.CompletedTask : firstReady.Task;
    /// <summary>Ends after final shutdown and cleanup, not after an intermediate disconnect.</summary>
    public Task Completion => bound ? Current.Completion : completion.Task;
    public event Action<RpcSession, RpcDisconnectInfo>? Disconnected;

    internal RpcOptions Options => options;
    internal CancellationToken LifetimeToken => Current.LifetimeToken;
    internal IRpcSessionDispatcher? Dispatcher => Current.Dispatcher;
    internal IRpcSessionDispatcher GetOrCreateDispatcher(Func<IRpcSessionDispatcher> factory) =>
        Current.GetOrCreateDispatcher(factory);

    // A connection-bound view cannot accidentally send on a later connection.
    internal RpcSession CaptureConnection() => bound ? this : new RpcSession(Current);
    internal void Configure(Action<RpcSession>? configure)
    {
        configuring = true;
        try
        {
            configure?.Invoke(this);
        }
        catch (Exception error)
        {
            configurationError = error;
        }
        finally
        {
            configuring = false;
        }
    }
    internal void Stop()
    {
        lock (sync)
        {
            if (disposal is null && !Completion.IsCompleted)
            {
                localStopping = true;
                lifetime.Cancel();
            }
        }
    }

    private RpcSessionConnection Current
    {
        get
        {
            lock (sync)
            {
                return current ?? throw new IOException("The RPC session is not connected.");
            }
        }
    }

    public void Start()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposal is not null, this);
            if (bound || started || configuring)
            {
                throw new InvalidOperationException("The RPC session can be started only once.");
            }

            lifetime.Token.ThrowIfCancellationRequested();
            started = true;
            _ = RunAsync();
        }
    }

    private async Task RunAsync()
    {
        Exception? failure = null;
        try
        {
            if (configurationError is not null)
            {
                if (supplied is not null)
                {
                    try
                    {
                        await supplied.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception closeError)
                    {
                        throw RpcSessionConnection.CombineErrors(configurationError, closeError);
                    }
                }
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(configurationError).Throw();
            }
            int retries = 0;
            while (true)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                Volatile.Write(ref state, (int)RpcSessionState.Connecting);
                RpcSessionConnection? connection = null;
                bool retryable = false;
                long? readyAt = null;
                Exception? error = null;
                bool initializationInterrupted = false;
                try
                {
                    ITransportConnection transport;
                    try
                    {
                        transport = supplied ?? await connector!(lifetime.Token).ConfigureAwait(false);
                    }
                    catch (Exception dialError) when (IsTransportError(dialError))
                    {
                        retryable = true;
                        throw;
                    }

                    connection = new RpcSessionConnection(transport, options, serializer, OnError,
                        lifetime.Token, OnRequestFlowAsync, OnCancelAsync, timeProvider);
                    lock (sync)
                    {
                        current = connection;
                    }

                    Volatile.Write(ref state, (int)RpcSessionState.Initializing);
                    if (setup is not null)
                    {
                        await InitializeAsync(connection, setup).ConfigureAwait(false);
                    }

                    connection.LifetimeToken.ThrowIfCancellationRequested();
                    connection.ActivateHandlers();
                    Volatile.Write(ref state, (int)RpcSessionState.Ready);
                    readyAt = timeProvider.GetTimestamp();
                    firstReady.TrySetResult();
                    await connection.Completion.ConfigureAwait(false);
                }
                catch (Exception caught)
                {
                    error = caught;
                    initializationInterrupted = !readyAt.HasValue && caught is OperationCanceledException &&
                        connection?.LifetimeToken.IsCancellationRequested == true &&
                        !lifetime.IsCancellationRequested;
                }
                finally
                {
                    lock (sync)
                    {
                        current = null;
                    }

                    if (connection is not null)
                    {
                        try
                        {
                            await connection.DisposeAsync().ConfigureAwait(false);
                        }
                        catch (Exception closeError)
                        {
                            if (error is null || error is OperationCanceledException && connection.Completion.IsFaulted)
                            {
                                error = closeError;
                            }
                            else if (!ReferenceEquals(error, closeError))
                            {
                                error = RpcSessionConnection.CombineErrors(error, closeError);
                            }
                        }
                    }
                }

                if (connection is not null)
                {
                    if (initializationInterrupted && connection.TransportFailed && error is OperationCanceledException)
                    {
                        error = connection.TerminalError ?? error;
                    }
                    error ??= connection.TerminalError;
                    // Only errors recorded at transport boundaries can trigger redial.
                    retryable = connection.TransportFailed && !connection.ApplicationFailed &&
                        connection.IsTransportFailure(error);
                }

                bool stopping = localStopping || lifetime.IsCancellationRequested;
                if (readyAt.HasValue && reconnect is not null && connection?.DisconnectedAt is long disconnectedAt &&
                    timeProvider.GetElapsedTime(readyAt.Value, disconnectedAt) >= reconnect.ResetAfter)
                {
                    retries = 0;
                }

                bool retry = !stopping && retryable && reconnect is not null && retries < reconnect.MaxRetries;
                if (connection is not null)
                {
                    bool remoteFailure = connection.TerminalError is not (null or ObjectDisposedException or OperationCanceledException);
                    var reason = stopping && !remoteFailure ? RpcDisconnectReason.LocalStop :
                        connection.PeerClosed ? RpcDisconnectReason.PeerClosed :
                        retryable ? RpcDisconnectReason.TransportFailure : RpcDisconnectReason.Failure;
                    try
                    {
                        Disconnected?.Invoke(this, new(reason, error, retries, retry));
                    }
                    catch (Exception observerError)
                    {
                        failure = observerError;
                        break;
                    }
                }

                bool cleanEof = connection?.PeerClosed == true && connection.Completion.IsCompletedSuccessfully &&
                    ReferenceEquals(error, connection.TerminalError);
                if (stopping)
                {
                    bool expectedShutdown = connection?.ApplicationFailed != true &&
                        (cleanEof || error is OperationCanceledException ||
                            error is ObjectDisposedException && ReferenceEquals(error, connection?.TerminalError));
                    if (error is not null && !expectedShutdown)
                    {
                        failure = error;
                    }
                    break;
                }

                if (!retry)
                {
                    if (retryable && reconnect is not null || error is not null && !cleanEof)
                    {
                        failure = error ?? new IOException("The RPC connection closed.");
                    }

                    break;
                }

                Volatile.Write(ref state, (int)RpcSessionState.Reconnecting);
                await Task.Delay(reconnect!.Delay(++retries), timeProvider, lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            Volatile.Write(ref state, (int)(failure is null ? RpcSessionState.Closed : RpcSessionState.Faulted));
            if (failure is null)
            {
                firstReady.TrySetException(new IOException("The RPC session ended before becoming ready."));
                completion.TrySetResult();
            }
            else
            {
                firstReady.TrySetException(failure);
                completion.TrySetException(failure);
            }
        }
    }

    private static bool IsTransportError(Exception error) => error is IOException or SocketException;

    private async Task InitializeAsync(RpcSessionConnection connection, Func<RpcSession, CancellationToken, Task> initialize)
    {
        InitializationScope? previous = activeInitialization.Value;
        var scope = new InitializationScope(this);
        activeInitialization.Value = scope;
        try
        {
            await initialize(this, connection.LifetimeToken).ConfigureAwait(false);
        }
        finally
        {
            scope.Complete();
            activeInitialization.Value = previous;
        }
    }

    public Task<Message> Request<T>(string target, string authorization, string traceParent,
        IReadOnlyList<KeyValuePair<string, string>> headers, T? arguments, List<Payload> otherPayloads,
        CancellationToken cancellationToken) =>
        Current.Request(target, authorization, traceParent, headers, arguments, otherPayloads, cancellationToken);

    public Task<Message> Request<T>(string target, string authorization,
        IReadOnlyList<KeyValuePair<string, string>> headers, T? arguments, List<Payload> otherPayloads,
        CancellationToken cancellationToken) =>
        Current.Request(target, authorization, headers, arguments, otherPayloads, cancellationToken);

    public Task<Message> Request(string target, string authorization, string traceParent,
        IReadOnlyList<KeyValuePair<string, string>> headers, ReadOnlyMemory<byte> arguments,
        List<Payload> otherPayloads, CancellationToken cancellationToken) =>
        Current.Request(target, authorization, traceParent, headers, arguments, otherPayloads, cancellationToken);

    public Task<Message> Request(string target, string authorization,
        IReadOnlyList<KeyValuePair<string, string>> headers, ReadOnlyMemory<byte> arguments,
        List<Payload> otherPayloads, CancellationToken cancellationToken) =>
        Current.Request(target, authorization, headers, arguments, otherPayloads, cancellationToken);

    public Task<RpcRequestFlow> StartRequestAsync(string target, string authorization, string traceParent,
        IReadOnlyList<KeyValuePair<string, string>> headers, ReadOnlyMemory<byte> arguments, List<Payload> otherPayloads,
        Func<Message, CancellationToken, Task>? onNotification,
        RpcNotificationOverflowPolicy overflow = RpcNotificationOverflowPolicy.FailFlow, CancellationToken cancellationToken = default) =>
        Current.StartRequestAsync(target, authorization, traceParent, headers, arguments, otherPayloads,
            onNotification, overflow, cancellationToken);

    /// <summary>Stops the session and awaits cleanup. Its own initializer stops without joining itself.</summary>
    public ValueTask DisposeAsync()
    {
        lock (sync)
        {
            if (bound)
            {
                throw new InvalidOperationException("A connection-bound interface view does not own the session.");
            }

            Task stop = BeginStop();
            if (activeInitialization.Value is { IsActive: true } scope && ReferenceEquals(scope.Session, this))
            {
                return new(stop);
            }
            return new(disposal ??= Task.Run(DisposeCoreAsync));
        }
    }

    private async Task DisposeCoreAsync()
    {
        Exception? failure = null;
        try
        {
            try
            {
                await BeginStop().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failure = error;
            }
            if (!started)
            {
                if (supplied is not null)
                {
                    try
                    {
                        await supplied.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        failure = RpcSessionConnection.CombineErrors(failure, error);
                    }
                }

                if (failure is null)
                {
                    firstReady.TrySetException(new ObjectDisposedException(nameof(RpcSession)));
                    completion.TrySetResult();
                    Volatile.Write(ref state, (int)RpcSessionState.Closed);
                }
                else
                {
                    firstReady.TrySetException(failure);
                    completion.TrySetException(failure);
                    Volatile.Write(ref state, (int)RpcSessionState.Faulted);
                }
            }

            try
            {
                await Completion.ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failure = RpcSessionConnection.CombineErrors(failure, error);
            }
        }
        finally
        {
            lifetime.Dispose();
        }
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private Task BeginStop()
    {
        lock (sync)
        {
            return stopping ??= Task.Run(StopCoreAsync);
        }
    }

    private async Task StopCoreAsync()
    {
        localStopping = true;
        RpcSessionConnection? closing;
        lock (sync)
        {
            closing = current;
        }
        Task? closingTask = closing?.StopForDisposalAsync();
        Exception? failure = null;
        try
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        if (closingTask is not null)
        {
            try
            {
                await closingTask.ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failure = RpcSessionConnection.CombineErrors(failure, error);
            }
        }
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed class InitializationScope(RpcSession session)
    {
        private int active = 1;
        public RpcSession Session { get; } = session;
        public bool IsActive => Volatile.Read(ref active) != 0;
        public void Complete() => Volatile.Write(ref active, 0);
    }
}
