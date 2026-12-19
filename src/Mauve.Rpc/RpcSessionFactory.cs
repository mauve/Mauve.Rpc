using Mauve.Rpc.Transport;

namespace Mauve.Rpc;

/// <summary>Explicit transport registration and defaults shared by established and accepted sessions.</summary>
public sealed class RpcSessionFactory
{
    private readonly ITransportFactory[] transports;

    public RpcSessionFactory(params ITransportFactory[] transports)
    {
        ArgumentNullException.ThrowIfNull(transports);
        if (transports.Any(transport => transport is null))
        {
            throw new ArgumentException("Transport factories cannot be null.", nameof(transports));
        }

        this.transports = [.. transports];
    }

    public RpcOptions Options { get; init; } = new();
    public IArgumentSerializer? Serializer { get; init; }
    public RpcReconnectOptions? Reconnect { get; init; }
    public Action<RpcSession>? ConfigureSession { get; init; }
    public Func<RpcSession, CancellationToken, Task>? OnConnectedAsync { get; init; }
    public Action<Exception>? OnError { get; init; }
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public RpcSession CreateSession(Uri endpoint)
    {
        Validate();
        ITransportFactory transport = Resolve(endpoint);
        int limit = Options.MessageLimits.MaxMessageBytes;
        return CreateSession(token => transport.ConnectAsync(endpoint, limit, token));
    }

    /// <summary>The connector transfers a fresh connection on every successful call.</summary>
    public RpcSession CreateSession(RpcConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        Validate();
        return Configure(new(null, connector, Options, Serializer, Reconnect, OnConnectedAsync, TimeProvider));
    }

    /// <summary>Takes ownership of a supplied one-shot connection.</summary>
    public RpcSession CreateSession(ITransportConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Validate();
        return Configure(new(connection, null, Options, Serializer, null, OnConnectedAsync));
    }

    public Task<RpcSession> ConnectAsync(Uri endpoint, CancellationToken cancellationToken = default) =>
        StartAsync(CreateSession(endpoint), cancellationToken);
    public Task<RpcSession> ConnectAsync(RpcConnector connector, CancellationToken cancellationToken = default) =>
        StartAsync(CreateSession(connector), cancellationToken);
    public Task<RpcSession> ConnectAsync(ITransportConnection connection, CancellationToken cancellationToken = default) =>
        StartAsync(CreateSession(connection), cancellationToken);

    private static async Task<RpcSession> StartAsync(RpcSession session, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session.Start();
            await session.FirstReady.WaitAsync(cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch (Exception error)
        {
            try
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupError) when (ReferenceEquals(error, cleanupError))
            {
                // Completion and disposal expose the same terminal failure.
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException("RPC startup and cleanup both failed.", error, cleanupError);
            }
            throw;
        }
    }

    public RpcSessionListener Listen(Uri endpoint)
    {
        ValidateListener();
        return Listen(Resolve(endpoint).Listen(endpoint, Options.MessageLimits.MaxMessageBytes));
    }

    /// <summary>Takes ownership and starts accepting sessions immediately.</summary>
    public RpcSessionListener Listen(ITransportListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        ValidateListener();
        var owner = new RpcSessionListener(listener, Options, Serializer)
        {
            OnError = OnError,
            ConfigureSession = ConfigureSession,
            OnSessionAsync = OnConnectedAsync ?? ((_, _) => Task.CompletedTask)
        };
        _ = owner.RunAsync();
        return owner;
    }

    private RpcSession Configure(RpcSession session)
    {
        session.OnError = OnError;
        session.Configure(ConfigureSession);
        return session;
    }

    private void Validate()
    {
        ArgumentNullException.ThrowIfNull(Options);
        ArgumentNullException.ThrowIfNull(TimeProvider);
        Options.Validate();
        Reconnect?.Validate();
    }

    private void ValidateListener()
    {
        Validate();
        if (OnError is null)
        {
            throw new InvalidOperationException("Configure OnError before listening.");
        }
    }

    private ITransportFactory Resolve(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri)
        {
            throw new ArgumentException("The transport endpoint must be absolute.", nameof(endpoint));
        }

        ITransportFactory[] matches = [.. transports.Where(transport => transport.SupportsUri(endpoint))];
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new NotSupportedException("No registered transport supports the endpoint."),
            _ => throw new InvalidOperationException("Multiple registered transports support the endpoint.")
        };
    }
}
