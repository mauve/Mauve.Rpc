using System.Runtime.ExceptionServices;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;

namespace Mauve.Rpc;

/// <summary>Sends one final response, supplying correlation fields from its request.</summary>
public delegate Task RpcRespondAsync(ushort statusCode, IReadOnlyList<Payload> payloads,
    IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken);

/// <summary>Handles an incoming request flow.</summary>
public delegate Task RpcRequestFlowHandlerAsync(RpcIncomingRequestFlow flow, CancellationToken cancellationToken);

/// <summary>Owns a bidirectional connection with concurrent requests in both directions.</summary>
/// <remarks>
/// Requests and responses have separate correlation spaces, so both peers may use the same ID.
/// Returned messages retain owned frame memory after disposal. Keep send buffers unchanged until
/// transmission completes. A canceled sent request occupies capacity until reply or disconnect.
/// </remarks>
internal sealed class RpcSessionConnection : IAsyncDisposable
{
    private readonly ITransportConnection connection;
    private readonly RpcOptions options;
    private readonly IArgumentSerializer? serializer;
    private IRpcSessionDispatcher? dispatcher;
    private readonly CancellationTokenSource lifetime;
    private readonly CancellationToken sessionToken;
    private readonly TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock sync = new();
    private readonly Dictionary<uint, RpcRequestFlow> pending = [];
    private readonly ObjectDisposedException disposalError = new(nameof(RpcSession));
    private uint nextId = 1;
    private Exception? terminalError;
    private Exception? sendFailure;
    private Exception? signaledFailure;
    private Exception? applicationError;
    private Task? stopping;
    private readonly TimeProvider timeProvider;
    private long? disconnectedAt;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Exception, Exception> transportErrors = new();

    internal RpcSessionConnection(ITransportConnection connection, RpcOptions options, IArgumentSerializer? serializer,
        Action<Exception>? onError, CancellationToken cancellationToken,
        RpcRequestFlowHandlerAsync? onRequestFlowAsync = null,
        Func<Message, Message, RpcRespondAsync, CancellationToken, Task>? onCancelAsync = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        options.Validate();
        this.connection = connection;
        this.options = options;
        this.serializer = serializer;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        sessionToken = lifetime.Token;
        OnRequestFlowAsync = onRequestFlowAsync;
        OnCancelAsync = onCancelAsync;
        OnError = onError;
        Completion = MonitorAsync();
    }

    /// <summary>Handles every incoming request, optionally sending notifications before its final response.</summary>
    public RpcRequestFlowHandlerAsync? OnRequestFlowAsync { get; set; }

    /// <summary>Handles cancellation requests for active incoming flows.</summary>
    /// <remarks>The response delegate is optional and accepts status 201 or 300 through 499.</remarks>
    public Func<Message, Message, RpcRespondAsync, CancellationToken, Task>? OnCancelAsync { get; set; }

    /// <summary>Reports application handler failures. Without an observer, failures fault the session.</summary>
    public Action<Exception>? OnError { get; set; }

    /// <summary>Completes on clean idle EOF or shutdown; faults on protocol, I/O, or pending-request disconnect failures.</summary>
    public Task Completion { get; }

    internal CancellationToken LifetimeToken => sessionToken;
    internal Exception? TerminalError => terminalError;
    internal bool TransportFailed { get; private set; }
    internal bool PeerClosed { get; private set; }
    internal bool ApplicationFailed { get; private set; }
    internal bool IsTransportFailure(Exception? error)
    {
        if (error is AggregateException combined)
        {
            var causes = combined.Flatten().InnerExceptions;
            return causes.Count != 0 && causes.All(cause => transportErrors.TryGetValue(cause, out _));
        }
        return error is not null && transportErrors.TryGetValue(error, out _);
    }
    internal long? DisconnectedAt { get { lock (sync) { return disconnectedAt; } } }
    internal int MaxPendingCancellations => options.MaxPendingCancellationsPerFlow;
    internal RpcOptions Options => options;
    internal IRpcSessionDispatcher? Dispatcher => Volatile.Read(ref dispatcher);

    internal IRpcSessionDispatcher GetOrCreateDispatcher(Func<IRpcSessionDispatcher> factory)
    {
        lock (sync)
        {
            if (terminalError is not null)
            {
                throw new IOException("The RPC connection is closed.", terminalError);
            }

            if (dispatcher is { } existing)
            {
                return existing;
            }

            IRpcSessionDispatcher created = factory();
            Volatile.Write(ref dispatcher, created);
            return created;
        }
    }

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
        RpcRequestFlow requestFlow = await StartRequestAsync(target, authorization, traceParent, headers,
            arguments, otherPayloads, null, RpcNotificationOverflowPolicy.FailFlow, cancellationToken).ConfigureAwait(false);
        return await requestFlow.Response.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Starts a flow whose notifications are delivered in wire order without blocking the receive loop.</summary>
    public async Task<RpcRequestFlow> StartRequestAsync(string target, string authorization, string traceParent,
        IReadOnlyList<KeyValuePair<string, string>> headers, ReadOnlyMemory<byte> arguments, List<Payload> otherPayloads,
        Func<Message, CancellationToken, Task>? onNotification,
        RpcNotificationOverflowPolicy overflow = RpcNotificationOverflowPolicy.FailFlow, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(otherPayloads);
        if (!Enum.IsDefined(overflow))
        {
            throw new ArgumentOutOfRangeException(nameof(overflow));
        }

        Payload[] payloads = [MessageCodec.Arguments(arguments), .. otherPayloads];
        uint id;
        RpcRequestFlow requestFlow;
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

            id = nextId;
            while (pending.ContainsKey(id))
            {
                id = id == uint.MaxValue ? 1 : id + 1;
            }

            nextId = id == uint.MaxValue ? 1 : id + 1;
            requestFlow = new RpcRequestFlow(this, id, target, traceParent, onNotification,
                options.NotificationQueueCapacity, overflow);
            pending.Add(id, requestFlow);
        }

        using CancellationTokenSource? linked = LinkSendCancellation(cancellationToken);
        CancellationToken sendToken = linked?.Token ?? sessionToken;
        try
        {
            ReadOnlyMemory<byte> frame;
            try
            {
                var header = new MessageWriterHeader(MessageType.Request, id, 0, 0, traceParent,
                    target, authorization, headers, MessageCodec.Descriptors(payloads));
                frame = await MessageCodec.EncodeAsync(header, payloads, options.MessageLimits, sendToken).ConfigureAwait(false);
            }
            catch
            {
                lock (sync)
                {
                    pending.Remove(id);
                }

                requestFlow.Fail(new OperationCanceledException("The request was not sent."));
                _ = ObserveDeliveryAsync(requestFlow);
                throw;
            }

            try
            {
                await connection.SendAsync(frame, sendToken).ConfigureAwait(false);
            }
            catch (TransportSendCanceledException error)
            {
                lock (sync)
                {
                    pending.Remove(id);
                }

                requestFlow.Fail(new OperationCanceledException("The request was not sent."));
                _ = ObserveDeliveryAsync(requestFlow);
                if (cancellationToken.IsCancellationRequested && error.CancellationToken != cancellationToken)
                {
                    throw new TransportSendCanceledException(error, cancellationToken);
                }
                throw;
            }
            catch (Exception error)
            {
                RecordSendFailure(error);
                await StopAsync().ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            return requestFlow;
        }
        finally
        {
            requestFlow.CompleteInitialSend();
        }
    }

    internal async Task SendCancelAsync(RpcRequestFlow requestFlow, ushort id, ReadOnlyMemory<byte> arguments,
        IReadOnlyList<Payload> otherPayloads, CancellationToken cancellationToken)
    {
        using CancellationTokenSource? linked = LinkSendCancellation(cancellationToken);
        CancellationToken sendToken = linked?.Token ?? sessionToken;
        Payload[] payloads = [MessageCodec.Arguments(arguments), .. otherPayloads];
        var header = new MessageWriterHeader(MessageType.Cancel, requestFlow.FlowId, id, 0,
            requestFlow.TraceParent, requestFlow.Target, "", [], MessageCodec.Descriptors(payloads));
        ReadOnlyMemory<byte> frame = await MessageCodec.EncodeAsync(header, payloads, options.MessageLimits, sendToken).ConfigureAwait(false);
        try
        {
            await connection.SendAsync(frame, sendToken).ConfigureAwait(false);
        }
        catch (TransportSendCanceledException error)
        {
            if (cancellationToken.IsCancellationRequested && error.CancellationToken != cancellationToken)
            {
                throw new TransportSendCanceledException(error, cancellationToken);
            }
            throw;
        }
        catch (Exception error)
        {
            RecordSendFailure(error);
            await StopAsync().ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task MonitorAsync()
    {
        Task receiving = ReceiveAsync();
        Exception? failure = null;
        try
        {
            if (connection is ITransportDisconnectSource source &&
                (await Task.WhenAny(receiving, source.Disconnected).ConfigureAwait(false) != receiving ||
                    source.Disconnected.IsCompleted))
            {
                TransportDisconnect close;
                try
                {
                    close = await source.Disconnected.ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    ApplicationFailed = true;
                    Interlocked.CompareExchange(ref applicationError, error, null);
                    failure = error;
                    close = new(TransportDisconnectReason.Failure, error);
                }
                if (close.Reason == TransportDisconnectReason.Failure)
                {
                    Exception? signaled = RecordSignaledFailure(close.Error);
                    if (signaled is not null)
                    {
                        failure = CombineErrors(failure, signaled);
                        close = close with { Error = signaled };
                    }
                }
                if (!receiving.IsCompleted)
                {
                    if (close.Reason == TransportDisconnectReason.PeerClosed)
                    {
                        Exception? pendingFailure = BeginPeerClose();
                        close = close with { Error = close.Error ?? pendingFailure };
                    }
                    else if (close.Reason == TransportDisconnectReason.Failure && close.Error is null)
                    {
                        close = close with { Error = new IOException("The transport reported a connection failure.") };
                    }
                    if (close.Error is not null && !IsExpectedShutdownError(close.Error))
                    {
                        lock (sync)
                        {
                            sendFailure ??= close.Error;
                        }

                        RecordTransportFailure(close.Error);
                        Fail(close.Error);
                    }

                    await StopAsync().ConfigureAwait(false);
                    await connection.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        catch (Exception error)
        {
            failure = CombineErrors(failure, error);
        }

        try
        {
            await receiving.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = CombineErrors(failure, error);
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private async Task ReceiveAsync()
    {
        var handlers = new Dictionary<uint, IncomingFlow>();
        var overloads = new Dictionary<uint, IncomingFlow>();
        var retiredHandlers = new List<IncomingFlow>();
        var retiredOverloads = new List<IncomingFlow>();
        Exception? failure = null;
        try
        {
            var reader = new MessageReader(options.MessageLimits);
            while (true)
            {
                ReadOnlyMemory<byte>? frame;
                try
                {
                    frame = await connection.ReceiveAsync(sessionToken).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    RecordTransportFailure(error);
                    throw;
                }
                if (frame is null)
                {
                    Exception? closeError = BeginPeerClose();
                    if (closeError is not null)
                    {
                        ExceptionDispatchInfo.Capture(closeError).Throw();
                    }
                    RpcRequestFlow[] finishing;
                    lock (sync)
                    {
                        finishing = [.. pending.Values];
                    }

                    if (finishing.Length != 0)
                    {
                        await StopAsync().ConfigureAwait(false);
                        await connection.DisposeAsync().ConfigureAwait(false);
                    }

                    foreach (RpcRequestFlow requestFlow in finishing)
                    {
                        await ObserveDeliveryAsync(requestFlow).ConfigureAwait(false);
                    }

                    lock (sync)
                    {
                        if (sendFailure is not null)
                        {
                            ExceptionDispatchInfo.Capture(sendFailure).Throw();
                        }
                    }

                    break;
                }

                foreach (uint completed in handlers.Where(pair => pair.Value.Work.IsCompleted && pair.Value.Cancellations.All(task => task.IsCompleted))
                    .Select(pair => pair.Key).ToArray())
                {
                    await handlers[completed].Work.ConfigureAwait(false);
                    await Task.WhenAll(handlers[completed].Cancellations).ConfigureAwait(false);
                    handlers.Remove(completed);
                }

                foreach (IncomingFlow completed in retiredHandlers.Where(flow => flow.Work.IsCompleted &&
                    flow.Cancellations.All(task => task.IsCompleted)).ToArray())
                {
                    await completed.Work.ConfigureAwait(false);
                    await Task.WhenAll(completed.Cancellations).ConfigureAwait(false);
                    retiredHandlers.Remove(completed);
                }

                foreach (uint completed in overloads.Where(pair => pair.Value.Work.IsCompleted).Select(pair => pair.Key).ToArray())
                {
                    await overloads[completed].Work.ConfigureAwait(false);
                    overloads.Remove(completed);
                }

                foreach (IncomingFlow completed in retiredOverloads.Where(flow => flow.Work.IsCompleted).ToArray())
                {
                    await completed.Work.ConfigureAwait(false);
                    retiredOverloads.Remove(completed);
                }

                Message message = reader.Read(frame.Value);
                if (message.MessageType is MessageType.Response or MessageType.Notification or MessageType.CancelResponse)
                {
                    ReceiveOutbound(message);
                    continue;
                }

                if (message.MessageType == MessageType.Cancel)
                {
                    if (message.StatusCode != 0)
                    {
                        throw new FormatException("Expected an RPC cancellation request with status zero.");
                    }

                    if (handlers.TryGetValue(message.FlowId, out IncomingFlow? flow) && !flow.IsFinal &&
                        message.MessageId > flow.LastCancelId)
                    {
                        flow.LastCancelId = message.MessageId;
                        foreach (Task completed in flow.Cancellations.Where(task => task.IsCompleted).ToArray())
                        {
                            await completed.ConfigureAwait(false);
                            flow.Cancellations.Remove(completed);
                        }

                        if (flow.Cancellations.Count >= options.MaxPendingCancellationsPerFlow)
                        {
                            throw new IOException("The RPC inbound cancellation request limit has been reached.");
                        }

                        flow.Cancellations.Add(Task.Run(() => RunCancelTrackedAsync((IncomingFlow)flow, message, sessionToken)));
                    }

                    continue;
                }

                if (message.StatusCode != 0)
                {
                    throw new FormatException("Expected an RPC request with status zero.");
                }

                if (message.MessageId != 0)
                {
                    continue;
                }

                if (handlers.TryGetValue(message.FlowId, out IncomingFlow? previous))
                {
                    if (!previous.IsFinal)
                    {
                        continue;
                    }

                    handlers.Remove(message.FlowId);
                    retiredHandlers.Add((IncomingFlow)previous);
                }
                else if (overloads.TryGetValue(message.FlowId, out IncomingFlow? previousOverload))
                {
                    if (!previousOverload.IsFinal)
                    {
                        continue;
                    }

                    overloads.Remove(message.FlowId);
                    retiredOverloads.Add((IncomingFlow)previousOverload);
                }

                if (handlers.Count + retiredHandlers.Count >= options.MaxInFlightRequests)
                {
                    if (overloads.Count + retiredOverloads.Count >= options.MaxInFlightRequests)
                    {
                        throw new IOException("The RPC overload response limit has been reached.");
                    }

                    var overload = new IncomingFlow(message);
                    overloads.Add(message.FlowId, overload);
                    overload.Work = SendOverloadAsync(overload, sessionToken);
                    continue;
                }

                var incoming = new IncomingFlow(message);
                handlers.Add(message.FlowId, incoming);
                incoming.Work = Task.Run(() => RunHandlerAsync(incoming, sessionToken));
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

            failure = outgoingFailure;
            if (!IsExpectedShutdownError(error))
            {
                failure = CombineErrors(failure, error);
            }
        }
        finally
        {
            try
            {
                try
                {
                    await StopAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    failure = CombineErrors(failure, error);
                }
                try
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    failure = CombineErrors(failure, error);
                }
                try
                {
                    await Task.WhenAll(handlers.Values.Concat(retiredHandlers)
                        .SelectMany(flow => flow.Cancellations.Append(flow.Work))
                        .Concat(overloads.Values.Concat(retiredOverloads).Select(flow => flow.Work))).ConfigureAwait(false);
                }
                catch (Exception error) when (IsExpectedShutdownError(error) && !ApplicationFailed)
                {
                }
                catch (Exception error)
                {
                    failure = CombineErrors(failure, error is OperationCanceledException ? applicationError ?? error : error);
                }
                finally
                {
                    RpcRequestFlow[] remaining;
                    lock (sync)
                    {
                        remaining = [.. pending.Values];
                    }

                    foreach (RpcRequestFlow requestFlow in remaining)
                    {
                        await ObserveDeliveryAsync(requestFlow).ConfigureAwait(false);
                    }

                    lock (sync)
                    {
                        pending.Clear();
                    }
                }
            }
            finally
            {
                lifetime.Dispose();
            }
        }
        if (failure is null && ApplicationFailed)
        {
            failure = applicationError;
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private void ReceiveOutbound(Message message)
    {
        if (message.MessageType == MessageType.CancelResponse &&
            message.StatusCode != 201 && message.StatusCode is not (>= 300 and <= 499))
        {
            throw new FormatException("Invalid RPC cancellation response status.");
        }

        if (message.MessageType == MessageType.Notification && message.StatusCode != 0)
        {
            throw new FormatException("Expected an RPC notification with status zero.");
        }

        RpcRequestFlow? requestFlow;
        lock (sync)
        {
            if (!pending.TryGetValue(message.FlowId, out requestFlow))
            {
                return;
            }
        }

        switch (message.MessageType)
        {
            case MessageType.Response when message.MessageId == 0:
                requestFlow.ReceiveFinal(message);
                break;
            case MessageType.Notification when message.MessageId == 0:
                requestFlow.ReceiveNotification(message);
                break;
            case MessageType.CancelResponse:
                requestFlow.ReceiveCancelResponse(message);
                break;
        }
    }

    internal async Task ReleaseAfterDeliveryAsync(RpcRequestFlow requestFlow)
    {
        await ObserveDeliveryAsync(requestFlow).ConfigureAwait(false);
        lock (sync)
        {
            pending.Remove(requestFlow.FlowId);
        }
    }

    private static async Task ObserveDeliveryAsync(RpcRequestFlow requestFlow)
    {
        try
        {
            await requestFlow.Delivery.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Delivery errors are exposed through the request flow response.
        }
    }

    private async Task RunHandlerAsync(IncomingFlow flow, CancellationToken cancellationToken)
    {
        try
        {
            using ActivityScope tracing = ActivityScope.StartServer(flow.Request.TraceParent);
            await initialized.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await HandleAsync(flow, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            RecordApplicationFailure(error, cancellationToken);
            await StopAfterFailureAsync(error).ConfigureAwait(false);
            throw;
        }
    }

    private async Task SendOverloadAsync(IncomingFlow flow, CancellationToken cancellationToken)
    {
        try
        {
            using ActivityScope tracing = ActivityScope.StartServer(flow.Request.TraceParent);
            await SendFlowMessageAsync(flow, MessageType.Response, flow.Request.MessageId, 503, [], [], cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task HandleAsync(IncomingFlow flow, CancellationToken cancellationToken)
    {
        Message request = flow.Request;
        RpcRequestFlowHandlerAsync? requestFlowHandler = OnRequestFlowAsync;
        async Task Respond(ushort status, IReadOnlyList<Payload> payloads,
            IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken token)
        {
            await SendFlowMessageAsync(flow, MessageType.Response, request.MessageId, status, payloads, headers, token).ConfigureAwait(false);
        }

        async Task Notify(ushort status, IReadOnlyList<Payload> payloads,
            IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken token)
        {
            if (status != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(status), "A notification status must be zero.");
            }

            await SendFlowMessageAsync(flow, MessageType.Notification, request.MessageId, status, payloads, headers, token).ConfigureAwait(false);
        }

        try
        {
            var incoming = new RpcIncomingRequestFlow(request, Respond, Notify, () => flow.IsFinal);
            if (Dispatcher is not { } dispatcher ||
                !await dispatcher.TryHandleAsync(incoming, cancellationToken).ConfigureAwait(false))
            {
                if (requestFlowHandler is null)
                {
                    await Respond(501, [], [], cancellationToken).ConfigureAwait(false);
                    return;
                }

                await requestFlowHandler(incoming, cancellationToken).ConfigureAwait(false);
            }

            if (!flow.IsFinal)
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
            if (IsTransportFailure(error))
            {
                throw;
            }
            if (cancellationToken.IsCancellationRequested)
            {
                RecordApplicationFailure(error, cancellationToken);
            }
            if (OnError is not { } reportError)
            {
                throw new InvalidOperationException("An RPC handler failed without a configured error observer.", error);
            }

            ReportError(reportError, error);
            if (!flow.IsFinal)
            {
                await SendFlowMessageAsync(flow, MessageType.Response, request.MessageId, 500, [], [], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task RunCancelAsync(IncomingFlow flow, Message cancellation, CancellationToken cancellationToken)
    {
        await initialized.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (flow.IsFinal)
        {
            return;
        }

        int responded = 0;
        async Task Respond(ushort status, IReadOnlyList<Payload> payloads,
            IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken token)
        {
            if (status != 201 && status is not (>= 300 and <= 499))
            {
                throw new ArgumentOutOfRangeException(nameof(status), "A cancellation response status must be 201 or 300 through 499.");
            }

            if (Interlocked.Exchange(ref responded, 1) != 0)
            {
                throw new InvalidOperationException("A cancellation request may receive only one response.");
            }

            await SendFlowMessageAsync(flow, MessageType.CancelResponse, cancellation.MessageId, status, payloads, headers, token).ConfigureAwait(false);
        }

        try
        {
            if (Dispatcher is { } dispatcher &&
                await dispatcher.TryCancelAsync(flow.Request, cancellation, Respond, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            if (OnCancelAsync is { } handler)
            {
                await handler(flow.Request, cancellation, Respond, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            if (IsTransportFailure(error))
            {
                throw;
            }
            if (cancellationToken.IsCancellationRequested)
            {
                RecordApplicationFailure(error, cancellationToken);
            }
            if (OnError is not { } reportError)
            {
                throw new InvalidOperationException("An RPC cancellation handler failed without a configured error observer.", error);
            }

            ReportError(reportError, error);
        }
    }

    private async Task RunCancelTrackedAsync(IncomingFlow flow, Message cancellation, CancellationToken cancellationToken)
    {
        try
        {
            using ActivityScope tracing = ActivityScope.StartServer(flow.Request.TraceParent);
            await RunCancelAsync(flow, cancellation, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            RecordApplicationFailure(error, cancellationToken);
            await StopAfterFailureAsync(error).ConfigureAwait(false);
            throw;
        }
    }

    private async Task SendFlowMessageAsync(IncomingFlow flow, MessageType type, ushort messageId, ushort status,
        IReadOnlyList<Payload> payloads, IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken)
    {
        using CancellationTokenSource? linked = LinkSendCancellation(cancellationToken);
        CancellationToken sendToken = linked?.Token ?? sessionToken;
        await flow.SendGate.WaitAsync(sendToken).ConfigureAwait(false);
        try
        {
            if (flow.IsFinal)
            {
                if (type == MessageType.CancelResponse)
                {
                    return;
                }

                throw new InvalidOperationException("The RPC flow has already sent its final response.");
            }

            var header = new MessageWriterHeader(type, flow.Request.FlowId, messageId, status, flow.Request.TraceParent,
                flow.Request.Target, "", headers, MessageCodec.Descriptors(payloads));
            ReadOnlyMemory<byte> frame = await MessageCodec.EncodeAsync(header, payloads, options.MessageLimits, sendToken).ConfigureAwait(false);
            if (type == MessageType.Response)
            {
                flow.MarkFinal();
            }

            try
            {
                await connection.SendAsync(frame, sendToken).ConfigureAwait(false);
            }
            catch (TransportSendCanceledException error) when (type == MessageType.Notification)
            {
                if (cancellationToken.IsCancellationRequested && error.CancellationToken != cancellationToken)
                {
                    throw new TransportSendCanceledException(error, cancellationToken);
                }
                throw;
            }
            catch (Exception error)
            {
                RecordSendFailure(error);
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            flow.SendGate.Release();
        }
    }

    private CancellationTokenSource? LinkSendCancellation(CancellationToken cancellationToken) =>
        cancellationToken.CanBeCanceled && cancellationToken != sessionToken ?
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken) : null;

    private void RecordSendFailure(Exception error)
    {
        RecordTransportFailure(error);
        lock (sync)
        {
            if (IsExpectedShutdownError(error) || PeerClosed && terminalError is EndOfStreamException &&
                !ReferenceEquals(error, terminalError) && IsTransportFailure(error))
            {
                return;
            }
            sendFailure ??= error;
            Fail(error);
        }
    }

    private void RecordTransportFailure(Exception error)
    {
        if (error is AggregateException combined)
        {
            foreach (Exception cause in combined.Flatten().InnerExceptions)
            {
                RecordTransportFailure(cause);
            }
            return;
        }
        if (error is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            TransportFailed = true;
            transportErrors.GetValue(error, static value => value);
            MarkDisconnected();
        }
    }

    private void RecordApplicationFailure(Exception error, CancellationToken cancellationToken)
    {
        if (!(error is OperationCanceledException && cancellationToken.IsCancellationRequested) &&
            !IsTransportFailure(error))
        {
            ApplicationFailed = true;
            Interlocked.CompareExchange(ref applicationError, error, null);
        }
    }

    private void ReportError(Action<Exception> observer, Exception error)
    {
        try
        {
            observer(error);
        }
        catch (Exception observerError)
        {
            ApplicationFailed = true;
            Interlocked.Exchange(ref applicationError, observerError);
            throw;
        }
    }

    private void MarkDisconnected()
    {
        lock (sync)
        {
            disconnectedAt ??= timeProvider.GetTimestamp();
        }
    }

    private Exception? BeginPeerClose()
    {
        TransportFailed = true;
        MarkDisconnected();
        if (connection is ITransportDisconnectSource source && source.Disconnected.IsCompletedSuccessfully &&
            source.Disconnected.Result is { Reason: TransportDisconnectReason.Failure } close)
        {
            return RecordSignaledFailure(close.Error);
        }
        PeerClosed = true;
        lock (sync)
        {
            if (sendFailure is not null)
            {
                return sendFailure;
            }
            bool unfinished = pending.Values.Any(flow => !flow.IsEnded);
            terminalError ??= new EndOfStreamException(unfinished ?
                "The peer closed the connection with outstanding RPC requests." : "The peer closed the RPC connection.");
            transportErrors.GetValue(terminalError, static value => value);
            return unfinished ? terminalError : null;
        }
    }

    private Exception? RecordSignaledFailure(Exception? error)
    {
        lock (sync)
        {
            error = signaledFailure ??= error ?? new IOException("The transport reported a connection failure.");
        }
        if (error is OperationCanceledException && IsExpectedShutdownError(error) &&
            !(PeerClosed && terminalError is EndOfStreamException))
        {
            return null;
        }
        RecordTransportFailure(error);
        lock (sync)
        {
            sendFailure ??= error;
        }
        Fail(error);
        return error;
    }

    private void Fail(Exception error)
    {
        lock (sync)
        {
            terminalError ??= error;
            foreach (RpcRequestFlow response in pending.Values)
            {
                response.Fail(error);
            }

        }
    }

    private Task StopAsync()
    {
        lock (sync)
        {
            return stopping ??= lifetime.CancelAsync();
        }
    }

    private bool IsExpectedShutdownError(Exception error)
    {
        if (error is AggregateException combined)
        {
            var causes = combined.Flatten().InnerExceptions;
            return causes.Count != 0 && causes.All(IsExpectedShutdownError);
        }
        return sessionToken.IsCancellationRequested && (error is OperationCanceledException ||
            error is IOException or System.Net.Sockets.SocketException or ObjectDisposedException &&
                (ReferenceEquals(terminalError, disposalError) ||
                    ApplicationFailed && terminalError is not null && !IsTransportFailure(terminalError) ||
                    PeerClosed && terminalError is EndOfStreamException &&
                        !ReferenceEquals(error, terminalError) && IsTransportFailure(error)));
    }

    private async Task StopAfterFailureAsync(Exception error)
    {
        Fail(error);
        try
        {
            await StopForDisposalAsync().ConfigureAwait(false);
        }
        catch (Exception closeError)
        {
            throw CombineErrors(error, closeError);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Exception? failure = null;
        try
        {
            await StopForDisposalAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        try
        {
            await Completion.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = CombineErrors(failure, error);
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    internal async Task StopForDisposalAsync()
    {
        Fail(disposalError);
        Task stopping = StopAsync();
        Exception? failure = null;
        try
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        try
        {
            await stopping.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = CombineErrors(failure, error);
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    internal static Exception CombineErrors(Exception? failure, Exception error)
    {
        if (failure is null || ReferenceEquals(failure, error))
        {
            return error;
        }
        if (error is AggregateException combined &&
            combined.Flatten().InnerExceptions.Any(candidate => ReferenceEquals(candidate, failure)))
        {
            return error;
        }
        if (failure is AggregateException existing &&
            existing.Flatten().InnerExceptions.Any(candidate => ReferenceEquals(candidate, error)))
        {
            return failure;
        }
        if (failure is AggregateException prior && error is AggregateException next)
        {
            var previous = prior.Flatten().InnerExceptions;
            var additional = next.Flatten().InnerExceptions;
            if (additional.All(cause => previous.Any(candidate => ReferenceEquals(candidate, cause))))
            {
                return failure;
            }
            if (previous.All(cause => additional.Any(candidate => ReferenceEquals(candidate, cause))))
            {
                return error;
            }
            return new AggregateException("RPC execution and cleanup both failed.",
                previous.Concat(additional).Distinct<Exception>(ReferenceEqualityComparer.Instance));
        }
        return new AggregateException("RPC execution and cleanup both failed.", failure, error);
    }

    private sealed class IncomingFlow(Message request)
    {
        private int final;
        internal Message Request { get; } = request;
        internal SemaphoreSlim SendGate { get; } = new(1, 1);
        internal Task Work { get; set; } = Task.CompletedTask;
        internal List<Task> Cancellations { get; } = [];
        internal ushort LastCancelId { get; set; }
        internal bool IsFinal => Volatile.Read(ref final) != 0;
        internal void MarkFinal() => Volatile.Write(ref final, 1);
    }

}
