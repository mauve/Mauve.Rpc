namespace Mauve.Rpc.Protocol;

/// <summary>Receives the portions of a caller-delimited frame.</summary>
/// <remarks>Chunks are tentative until the frame parser reports completion.</remarks>
public interface IFrameReceiver
{
    /// <summary>Receives nonempty frame bytes, borrowed only until this callback returns.</summary>
    /// <param name="chunk">The next frame bytes in wire order.</param>
    void OnFrameChunk(ReadOnlyMemory<byte> chunk);
}
