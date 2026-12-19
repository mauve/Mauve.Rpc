using Mauve.Rpc.Protocol;

namespace Mauve.Rpc;

/// <summary>Per-message and concurrency limits. Raw transports provide no authentication.</summary>
public sealed record RpcOptions
{
    public MessageReaderLimits MessageLimits { get; init; } = new(16 * 1024 * 1024, 64 * 1024, 16, 8 * 1024 * 1024);
    public int MaxInFlightRequests { get; init; } = 64;
    public int MaxSessions { get; init; } = 128;
    public int MaxPendingCancellationsPerFlow { get; init; } = 64;
    public int NotificationQueueCapacity { get; init; } = 64;

    /// <summary>Maximum interface-valued result exports this peer creates on one session.</summary>
    public int MaxInterfaceExports { get; init; } = 1024;

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(MessageLimits);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MessageLimits.MaxMessageBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MessageLimits.MaxHeaderBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(MessageLimits.MaxPayloadBytes);
        if (MessageLimits.MaxPayloadCount is < 1 or > 255)
        {
            throw new ArgumentOutOfRangeException(nameof(MessageLimits), "Payload count must be between 1 and 255.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxInFlightRequests);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSessions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPendingCancellationsPerFlow);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(NotificationQueueCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxInterfaceExports);
    }
}

/// <summary>Application-owned argument serialization, independent of any concrete CBOR library.</summary>
public interface IArgumentSerializer
{
    /// <summary>Returns a complete CBOR value whose memory remains stable until the request is sent.</summary>
    ReadOnlyMemory<byte> Serialize<T>(T value);
}
