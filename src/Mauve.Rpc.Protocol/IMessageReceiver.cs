namespace Mauve.Rpc.Protocol;

/// <summary>Receives a message header and its uninterpreted payloads in wire order.</summary>
/// <remarks>
/// Events are tentative until the parser completes and the caller verifies the frame boundary.
/// Discard them if parsing fails or the frame has trailing data.
/// </remarks>
public interface IMessageReceiver : IHeaderReceiver
{
    /// <summary>Starts a payload, including one whose size is zero.</summary>
    /// <param name="payload">The payload descriptor.</param>
    void OnPayloadStart(PayloadDescriptor payload);

    /// <summary>Receives nonempty payload bytes, borrowed only until this callback returns.</summary>
    /// <param name="chunk">The next bytes of the current payload.</param>
    void OnPayloadChunk(ReadOnlyMemory<byte> chunk);

    /// <summary>Ends the current payload. Zero-sized payloads have no chunk callback.</summary>
    void OnPayloadEnd();
}
