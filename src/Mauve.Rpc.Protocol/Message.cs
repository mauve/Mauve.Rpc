using System.Buffers;

namespace Mauve.Rpc.Protocol;

/// <summary>Identifies a request or response message.</summary>
public enum MessageType
{
    /// <summary>A request, encoded as <c>req</c>.</summary>
    Request,
    /// <summary>A response, encoded as <c>res</c>.</summary>
    Response
}

/// <summary>A parsed message whose trace context and payloads borrow the input frame.</summary>
/// <remarks>The caller must keep the frame alive and unchanged while using this message.</remarks>
public sealed class Message
{
    internal Message(MessageHeader header, ReadOnlyMemory<byte> traceParent, List<Payload> payloads)
    {
        MessageType = header.MessageType;
        MessageId = header.MessageId;
        SequenceId = header.SequenceId;
        StatusCode = header.StatusCode;
        TraceParent = traceParent;
        Target = header.Target;
        Authorization = header.Authorization;
        Headers = header.Headers;
        Payloads = payloads.AsReadOnly();
    }

    /// <summary>Gets the message type.</summary>
    public MessageType MessageType { get; }
    /// <summary>Gets the message identifier used by callers to correlate responses.</summary>
    public uint MessageId { get; }
    /// <summary>Gets the message sequence identifier.</summary>
    public uint SequenceId { get; }
    /// <summary>Gets the unsigned 16-bit status code.</summary>
    public ushort StatusCode { get; }
    /// <summary>Gets the 26-byte trace context, borrowed from the input frame.</summary>
    public ReadOnlyMemory<byte> TraceParent { get; }
    /// <summary>Gets the nonempty ASCII target.</summary>
    public string Target { get; }
    /// <summary>Gets the ASCII authorization value, which may be empty and may contain sensitive data.</summary>
    public string Authorization { get; }
    /// <summary>Gets custom headers with ASCII case-insensitive key lookup.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }
    /// <summary>
    /// Gets payloads in wire order. When present, the first is <c>arguments</c>;
    /// its empty content indicates omitted arguments.
    /// </summary>
    public IReadOnlyList<Payload> Payloads { get; }
}

/// <summary>A named payload whose content borrows memory from the input frame.</summary>
/// <param name="Name">The case-sensitive payload name.</param>
/// <param name="ContentType">The ASCII content type, possibly empty except for arguments.</param>
/// <param name="Content">The uninterpreted payload bytes.</param>
public sealed record Payload(string Name, string ContentType, ReadOnlySequence<byte> Content);
