namespace Mauve.Rpc.Protocol;

/// <summary>Resource limits applied to one complete message frame.</summary>
/// <param name="MaxMessageBytes">Maximum frame size in wire bytes, including payload framing.</param>
/// <param name="MaxHeaderBytes">Maximum total header size in bytes, including version and size.</param>
/// <param name="MaxPayloadCount">Maximum number of payloads.</param>
/// <param name="MaxPayloadBytes">Maximum content bytes of each payload, excluding framing.</param>
public sealed record MessageReaderLimits(int MaxMessageBytes, int MaxHeaderBytes, int MaxPayloadCount, int MaxPayloadBytes)
{
    internal bool IsValid => MaxMessageBytes >= 0 && MaxHeaderBytes >= 0 &&
        MaxPayloadCount >= 0 && MaxPayloadBytes >= 0;
}
