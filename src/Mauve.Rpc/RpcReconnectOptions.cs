namespace Mauve.Rpc;

/// <summary>Retries connections, never RPC requests. Null disables reconnect.</summary>
public sealed record RpcReconnectOptions
{
    public int MaxRetries { get; init; } = 5;
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan ResetAfter { get; init; } = TimeSpan.FromSeconds(30);

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MaxRetries);
        if (InitialDelay <= TimeSpan.Zero || MaxDelay < InitialDelay ||
            MaxDelay.TotalMilliseconds > uint.MaxValue - 1 || ResetAfter <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialDelay), "Reconnect delays must be positive and within timer limits.");
        }
    }

    internal TimeSpan Delay(int retry)
    {
        double cap = Math.Min(MaxDelay.TotalMilliseconds, InitialDelay.TotalMilliseconds * Math.Pow(2, retry - 1));
        return TimeSpan.FromMilliseconds(cap * (0.5 + Random.Shared.NextDouble() * 0.5));
    }
}

public enum RpcSessionState { Created, Connecting, Initializing, Ready, Reconnecting, Closed, Faulted }
public enum RpcDisconnectReason { PeerClosed, TransportFailure, Failure, LocalStop }
public sealed record RpcDisconnectInfo(RpcDisconnectReason Reason, Exception? Error, int RetryAttempt, bool WillRetry);
