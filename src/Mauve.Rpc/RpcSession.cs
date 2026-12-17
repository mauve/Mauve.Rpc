using System.Runtime.ExceptionServices;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;

namespace Mauve.Rpc;

/// <summary>Sends one final response, supplying correlation fields from its request.</summary>
public delegate Task RpcRespondAsync(ushort statusCode, IReadOnlyList<Payload> payloads,
    IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken);

/// <summary>Owns a bidirectional connection with concurrent requests in both directions.</summary>
/// <remarks>
/// Requests and responses have separate correlation spaces, so both peers may use the same ID.
/// Returned messages retain owned frame memory after disposal. Keep send buffers unchanged until
/// transmission completes. A canceled sent request occupies capacity until reply or disconnect.
/// </remarks>
public class RpcSession : IAsyncDisposable
{
    private readonly ITransportConnection connection;
    private readonly RpcOptions options;
    private readonly IArgumentSerializer? serializer;
    private readonly CancellationTokenSource lifetime;
    private readonly CancellationToken sessionToken;
    private readonly TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock sync = new();
    private readonly Dictionary<uint, TaskCompletionSource<Message>> pending = [];
    private readonly ObjectDisposedException disposalError = new(nameof(RpcSession));
    private ulong nextId = 1;
    private Exception? terminalError;
    private Exception? sendFailure;
    private Task? stopping;

    public RpcSession(ITransportConnection connection, RpcOptions? options = null,
        IArgumentSerializer? serializer = null,
        Func<Message, RpcRespondAsync, CancellationToken, Task>? onRequestAsync = null,
        Action<Exception>? onError = null)
        : this(connection, options ?? new RpcOptions(), serializer, onRequestAsync, onError, default, deferStart: false)
    {
    }

    internal RpcSession(ITransportConnection connection, RpcOptions options, IArgumentSerializer? serializer,
        Func<Message, RpcRespondAsync, CancellationToken, Task>? onRequestAsync,
        Action<Exception>? onError, CancellationToken cancellationToken, bool deferStart)
    {
        ArgumentNullException.ThrowIfNull(connection);
        options.Validate();
        this.connection = connection;
        this.options = options;
        this.serializer = serializer;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sessionToken = lifetime.Token;
        OnRequestAsync = onRequestAsync;
        OnError = onError;
        Completion = ReceiveAsync();
        if (!deferStart)
        {
            ActivateHandlers();
        }
    }

    /// <summary>Handles inbound requests regardless of which peer established the connection.</summary>
    /// <remarks>
    /// Await the response delegate before returning. Without a handler, requests receive 501.
    /// Configure an error observer to recover from application failures with a reported 500.
    /// </remarks>
    public Func<Message, RpcRespondAsync, CancellationToken, Task>? OnRequestAsync { get; set; }

    /// <summary>Reports application handler failures. Without an observer, failures fault the session.</summary>
    public Action<Exception>? OnError { get; set; }

    /// <summary>Completes on clean idle EOF or shutdown; faults on protocol, I/O, or pending-request disconnect failures.</summary>
    public Task Completion { get; }

    internal void ActivateHandlers() => initialized.SetResult();

    /// <summary>Serializes typed arguments using the application-supplied serializer.</summary>
    public Task<Message> Request<T>(string target, string authorization, string traceParent,
        IReadOnlyList<KeyValuePair<string, string>> headers, T? arguments, List<Payload> otherPayloads,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReadOnlyMemory<byte> encoded = arguments is null ? default :
            (serializer ?? throw new InvalidOperationException("Typed arguments require an IArgumentSerializer.")).Serialize(arguments);
        return Request(target, authorization, traceParent, headers, encoded, otherPayloads, cancellationToken);
    }

    /// <summary>Serializes typed arguments and automatically propagates W3C trace context.</summary>
    public Task<Message> Request<T>(string target, string authorization,
        IReadOnlyList<KeyValuePair<string, string>> headers, T? arguments, List<Payload> otherPayloads,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReadOnlyMemory<byte> encoded = arguments is null ? default :
            (serializer ?? throw new InvalidOperationException("Typed arguments require an IArgumentSerializer.")).Serialize(arguments);
        return Request(target, authorization, headers, encoded, otherPayloads, cancellationToken);
    }

    /// <summary>Sends raw CBOR arguments and automatically propagates W3C trace context.</summary>
    public async Task<Message> Request(string target, string authorization,
        IReadOnlyList<KeyValuePair<string, string>> headers, ReadOnlyMemory<byte> arguments, List<Payload> otherPayloads,
        CancellationToken cancellationToken)
    {
        using ActivityScope tracing = ActivityScope.StartClient();
        string traceParent = tracing.TraceParent;
        return await Request(target, authorization, traceParent, headers, arguments, otherPayloads,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends raw CBOR arguments without decoding them; empty means omitted arguments.</summary>
    /// <remarks>Requests may also be sent during server session initialization.</remarks>
    public async Task<Message> Request(string target, string authorization, string traceParent,
        IReadOnlyList<KeyValuePair<string, string>> headers, ReadOnlyMemory<byte> arguments, List<Payload> otherPayloads,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(otherPayloads);
        Payload[] payloads = [MessageCodec.Arguments(arguments), .. otherPayloads];
        uint id;
        var response = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (sync)
        {
            if (terminalError is not null)
            {
                throw new IOException("The RPC connection is closed.", terminalError);
            }

            if (pending.Count >= options.MaxInFlightRequests)
            {
                throw new InvalidOperationException("The RPC in-flight request limit has been reached.");
            }

            if (nextId > uint.MaxValue)
            {
                throw new InvalidOperationException("The connection has exhausted its request identifiers.");
            }

            id = (uint)nextId++;
            pending.Add(id, response);
        }

        ReadOnlyMemory<byte> frame;
        try
        {
            var header = new MessageWriterHeader(MessageType.Request, id, 0, 0, traceParent,
                target, authorization, headers, MessageCodec.Descriptors(payloads));
            frame = await MessageCodec.EncodeAsync(header, payloads, options.MessageLimits, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            lock (sync)
            {
                pending.Remove(id);
            }

            throw;
        }

        try
        {
            await connection.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            lock (sync)
            {
                sendFailure ??= error;
            }

            Fail(error);
            await StopAsync().ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return await response.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ReceiveAsync()
    {
        var handlers = new Dictionary<uint, Task>();
        try
        {
            var reader = new MessageReader(options.MessageLimits);
            while (true)
            {
                ReadOnlyMemory<byte>? frame = await connection.ReceiveAsync(sessionToken).ConfigureAwait(false);
                if (frame is null)
                {
                    lock (sync)
                    {
                        if (pending.Count != 0)
                        {
                            throw new EndOfStreamException("The peer closed the connection with outstanding RPC requests.");
                        }

                        terminalError ??= new EndOfStreamException("The peer closed the RPC connection.");
                    }

                    break;
                }

                foreach (uint completed in handlers.Where(pair => pair.Value.IsCompleted).Select(pair => pair.Key).ToArray())
                {
                    await handlers[completed].ConfigureAwait(false);
                    handlers.Remove(completed);
                }

                Message message = reader.Read(frame.Value);
                if (message.MessageType == MessageType.Response)
                {
                    ReceiveResponse(message);
                    continue;
                }

                if (message.SequenceId != 0 || message.StatusCode != 0)
                {
                    throw new FormatException("Expected an RPC request with sequence and status zero.");
                }

                if (handlers.ContainsKey(message.MessageId))
                {
                    throw new FormatException("Duplicate in-flight request identifier.");
                }

                if (handlers.Count >= options.MaxInFlightRequests)
                {
                    using (ActivityScope tracing = ActivityScope.StartServer(message.TraceParent))
                    {
                        await SendResponseAsync(message, 503, [], [], sessionToken).ConfigureAwait(false);
                    }
                    continue;
                }

                handlers.Add(message.MessageId, RunHandlerAsync(message, sessionToken));
            }
        }
        catch (Exception error)
        {
            Fail(error);
            Exception? outgoingFailure;
            lock (sync)
            {
                outgoingFailure = sendFailure;
            }

            if (outgoingFailure is not null)
            {
                ExceptionDispatchInfo.Capture(outgoingFailure).Throw();
            }

            if (!sessionToken.IsCancellationRequested)
            {
                throw;
            }
        }
        finally
        {
            try
            {
                await StopAsync().ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
                try
                {
                    await Task.WhenAll(handlers.Values).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (sessionToken.IsCancellationRequested)
                {
                }
            }
            finally
            {
                lifetime.Dispose();
            }
        }
    }

    private void ReceiveResponse(Message message)
    {
        if (message.SequenceId != 1)
        {
            throw new FormatException("Expected a final RPC response with sequence one.");
        }

        TaskCompletionSource<Message>? response;
        lock (sync)
        {
            if (!pending.Remove(message.MessageId, out response))
            {
                throw new FormatException("Response has no outstanding request identifier.");
            }
        }

        response.TrySetResult(message);
    }

    private async Task RunHandlerAsync(Message request, CancellationToken cancellationToken)
    {
        using ActivityScope tracing = ActivityScope.StartServer(request.TraceParent);
        try
        {
            await initialized.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await HandleAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task HandleAsync(Message request, CancellationToken cancellationToken)
    {
        if (OnRequestAsync is not { } handler)
        {
            await SendResponseAsync(request, 501, [], [], cancellationToken).ConfigureAwait(false);
            return;
        }

        int responded = 0;
        async Task Respond(ushort status, IReadOnlyList<Payload> payloads,
            IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken token)
        {
            ReadOnlyMemory<byte> frame = await EncodeResponseAsync(request, status, payloads, headers, token).ConfigureAwait(false);
            if (Interlocked.CompareExchange(ref responded, 1, 0) != 0)
            {
                throw new InvalidOperationException("A request may receive only one final response.");
            }

            try
            {
                await connection.SendAsync(frame, token).ConfigureAwait(false);
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        try
        {
            await handler(request, Respond, cancellationToken).ConfigureAwait(false);
            if (Volatile.Read(ref responded) == 0)
            {
                throw new InvalidOperationException("The request handler returned without responding.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            if (OnError is not { } reportError)
            {
                throw new InvalidOperationException("An RPC handler failed without a configured error observer.", error);
            }

            reportError(error);
            if (Interlocked.CompareExchange(ref responded, 1, 0) == 0)
            {
                await SendResponseAsync(request, 500, [], [], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task SendResponseAsync(Message request, ushort status, IReadOnlyList<Payload> payloads,
        IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> frame = await EncodeResponseAsync(request, status, payloads, headers, cancellationToken).ConfigureAwait(false);
        await connection.SendAsync(frame, cancellationToken).ConfigureAwait(false);
    }

    private Task<ReadOnlyMemory<byte>> EncodeResponseAsync(Message request, ushort status, IReadOnlyList<Payload> payloads,
        IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken)
    {
        var header = new MessageWriterHeader(MessageType.Response, request.MessageId, 1, status,
            request.TraceParent, request.Target, "", headers, MessageCodec.Descriptors(payloads));
        return MessageCodec.EncodeAsync(header, payloads, options.MessageLimits, cancellationToken);
    }

    private void Fail(Exception error)
    {
        lock (sync)
        {
            terminalError ??= error;
            foreach (TaskCompletionSource<Message> response in pending.Values)
            {
                response.TrySetException(error);
                _ = response.Task.Exception;
            }

            pending.Clear();
        }
    }

    private Task StopAsync()
    {
        lock (sync)
        {
            return stopping ??= lifetime.CancelAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Fail(disposalError);
        await StopAsync().ConfigureAwait(false);
        await connection.DisposeAsync().ConfigureAwait(false);
        await Completion.ConfigureAwait(false);
    }
}
