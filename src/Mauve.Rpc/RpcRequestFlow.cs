using System.Threading.Channels;
using Mauve.Rpc.Protocol;

namespace Mauve.Rpc;

/// <summary>Controls how a full notification queue is handled.</summary>
public enum RpcNotificationOverflowPolicy
{
    FailFlow,
    Drop
}

/// <summary>The result of a wire cancellation request.</summary>
/// <param name="Response">The received cancellation response, if one arrived before the final response.</param>
/// <param name="Cancelled">Whether the flow ended before a cancellation response arrived.</param>
public sealed record RpcCancelResult(Message? Response, bool Cancelled);

/// <summary>An outbound flow and its notifications, cancellation requests, and final response.</summary>
public sealed class RpcRequestFlow
{
    private readonly RpcSessionConnection session;
    private readonly Lock sync = new();
    private readonly Dictionary<ushort, TaskCompletionSource<RpcCancelResult>> cancellations = [];
    private readonly TaskCompletionSource<Message> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource initialSend = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Channel<Message>? notifications;
    private readonly Func<Message, CancellationToken, Task>? onNotification;
    private readonly RpcNotificationOverflowPolicy overflow;
    private readonly Task? delivery;
    private int nextMessageId = 1;
    private Task sendTail = Task.CompletedTask;
    private bool ended;
    private long dropped;

    internal RpcRequestFlow(RpcSessionConnection session, uint flowId, string target, string traceParent,
        Func<Message, CancellationToken, Task>? onNotification, int capacity, RpcNotificationOverflowPolicy overflow)
    {
        this.session = session;
        FlowId = flowId;
        Target = target;
        TraceParent = traceParent;
        this.onNotification = onNotification;
        this.overflow = overflow;
        if (onNotification is not null)
        {
            notifications = Channel.CreateBounded<Message>(new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait
            });
            delivery = Task.Run(DeliverAsync);
        }
    }

    public uint FlowId { get; }
    internal string Target { get; }
    internal string TraceParent { get; }
    internal Task Delivery
    {
        get
        {
            lock (sync)
            {
                return Task.WhenAll(delivery ?? Task.CompletedTask, sendTail, initialSend.Task);
            }
        }
    }
    internal void CompleteInitialSend() => initialSend.TrySetResult();
    internal bool IsEnded
    {
        get
        {
            lock (sync)
            {
                return ended;
            }
        }
    }
    /// <summary>Completes after the final response and all accepted notifications have been delivered.</summary>
    public Task<Message> Response => response.Task;
    /// <summary>Gets the number of notifications dropped due to the configured overflow policy.</summary>
    public long DroppedNotifications => Interlocked.Read(ref dropped);

    /// <summary>Sends a separately correlated cancellation request and waits for its outcome.</summary>
    public async Task<RpcCancelResult> CancelAsync(ReadOnlyMemory<byte> arguments, IReadOnlyList<Payload> otherPayloads,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(otherPayloads);
        Payload[] payloads = [.. otherPayloads];
        ushort id;
        Task previous;
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<RpcCancelResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (sync)
        {
            if (ended)
            {
                throw new InvalidOperationException("The RPC flow has already ended.");
            }

            if (cancellations.Count >= session.MaxPendingCancellations)
            {
                throw new InvalidOperationException("The RPC cancellation request limit has been reached.");
            }

            if (nextMessageId > ushort.MaxValue)
            {
                throw new InvalidOperationException("The RPC flow has exhausted its message identifiers.");
            }

            id = (ushort)nextMessageId++;
            cancellations.Add(id, completion);
            previous = sendTail;
            sendTail = sent.Task;
        }

        _ = SendCancelInOrderAsync(previous, sent, id, arguments, payloads, completion, cancellationToken);
        return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task SendCancelInOrderAsync(Task previous, TaskCompletionSource sent, ushort id,
        ReadOnlyMemory<byte> arguments, IReadOnlyList<Payload> otherPayloads,
        TaskCompletionSource<RpcCancelResult> completion, CancellationToken cancellationToken)
    {
        try
        {
            await previous.ConfigureAwait(false);
            lock (sync)
            {
                if (ended)
                {
                    return;
                }
            }

            await session.SendCancelAsync(this, id, arguments, otherPayloads, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            lock (sync)
            {
                cancellations.Remove(id);
            }

            completion.TrySetException(error);
            _ = completion.Task.Exception;
        }
        finally
        {
            sent.TrySetResult();
        }
    }

    /// <summary>Sends a cancellation request and invokes the callback once its outcome is known.</summary>
    public async Task CancelAsync(ReadOnlyMemory<byte> arguments, IReadOnlyList<Payload> otherPayloads,
        Func<RpcCancelResult, Task> onResult, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onResult);
        RpcCancelResult result = await CancelAsync(arguments, otherPayloads, cancellationToken).ConfigureAwait(false);
        await onResult(result).ConfigureAwait(false);
    }

    internal void ReceiveNotification(Message message)
    {
        lock (sync)
        {
            if (ended)
            {
                return;
            }
        }

        if (notifications is null)
        {
            Interlocked.Increment(ref dropped);
            return;
        }

        if (notifications.Writer.TryWrite(message))
        {
            return;
        }

        if (overflow == RpcNotificationOverflowPolicy.Drop)
        {
            Interlocked.Increment(ref dropped);
            return;
        }

        FailDelivery(new InvalidOperationException("The RPC notification queue limit has been reached."));
    }

    internal void ReceiveCancelResponse(Message message)
    {
        TaskCompletionSource<RpcCancelResult>? completion;
        lock (sync)
        {
            if (!cancellations.Remove(message.MessageId, out completion))
            {
                return;
            }
        }

        completion.TrySetResult(new RpcCancelResult(message, false));
    }

    internal void ReceiveFinal(Message message)
    {
        lock (sync)
        {
            if (ended)
            {
                return;
            }

            ended = true;
            foreach (TaskCompletionSource<RpcCancelResult> pending in cancellations.Values)
            {
                pending.TrySetResult(new RpcCancelResult(null, true));
            }

            cancellations.Clear();
        }

        notifications?.Writer.TryComplete();
        _ = CompleteAfterDeliveryAsync(message);
    }

    internal void Fail(Exception error)
    {
        lock (sync)
        {
            ended = true;
            foreach (TaskCompletionSource<RpcCancelResult> pending in cancellations.Values)
            {
                pending.TrySetException(error);
                _ = pending.Task.Exception;
            }

            cancellations.Clear();
        }

        notifications?.Writer.TryComplete(error);
        response.TrySetException(error);
        _ = response.Task.Exception;
    }

    private async Task CompleteAfterDeliveryAsync(Message message)
    {
        Exception? failure = null;
        try
        {
            await (delivery ?? Task.CompletedTask).ConfigureAwait(false);
            await initialSend.Task.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }

        _ = session.ReleaseAfterDeliveryAsync(this);
        if (failure is null)
        {
            response.TrySetResult(message);
        }
        else
        {
            response.TrySetException(failure);
        }
    }

    private async Task DeliverAsync()
    {
        try
        {
            await foreach (Message message in notifications!.Reader.ReadAllAsync(session.LifetimeToken).ConfigureAwait(false))
            {
                await onNotification!(message, session.LifetimeToken).ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            FailDelivery(error);
            throw;
        }
    }

    private void FailDelivery(Exception error)
    {
        notifications?.Writer.TryComplete(error);
        response.TrySetException(error);
    }
}

/// <summary>Methods available to the receiver of an incoming request.</summary>
public sealed class RpcIncomingRequestFlow
{
    private readonly Func<bool>? responseStarted;

    internal RpcIncomingRequestFlow(Message request, RpcRespondAsync respond, RpcRespondAsync notify,
        Func<bool>? responseStarted = null)
    {
        Request = request;
        RespondAsync = respond;
        NotifyAsync = notify;
        this.responseStarted = responseStarted;
    }

    /// <summary>True once the final response may have been written to the transport.</summary>
    internal bool ResponseStarted => responseStarted?.Invoke() ?? true;

    public Message Request { get; }
    public RpcRespondAsync RespondAsync { get; }
    public RpcRespondAsync NotifyAsync { get; }
}
