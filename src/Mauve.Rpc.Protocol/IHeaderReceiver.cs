namespace Mauve.Rpc.Protocol;

/// <summary>Receives a validated message header.</summary>
public interface IHeaderReceiver
{
    /// <summary>Receives the complete, owned header once.</summary>
    /// <param name="header">The validated header.</param>
    void OnHeader(MessageHeader header);
}
