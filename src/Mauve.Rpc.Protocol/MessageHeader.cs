using System.Collections.ObjectModel;

namespace Mauve.Rpc.Protocol;

/// <summary>A validated header and its payload descriptors.</summary>
/// <remarks>All data in this object is owned and remains valid after the callback returns.</remarks>
public sealed class MessageHeader
{
    internal MessageHeader(int size, MessageType messageType, uint flowId, ushort messageId, ushort statusCode, string traceParent,
        string target, string authorization, Dictionary<string, string> headers, List<PayloadDescriptor> payloads)
    {
        Size = size;
        MessageType = messageType;
        FlowId = flowId;
        MessageId = messageId;
        StatusCode = statusCode;
        TraceParent = traceParent;
        Target = target;
        Authorization = authorization;
        Headers = new ReadOnlyDictionary<string, string>(headers);
        Payloads = payloads.AsReadOnly();
    }

    /// <summary>Gets the total encoded header size, including version and size fields.</summary>
    public int Size { get; }
    /// <summary>Gets the message type.</summary>
    public MessageType MessageType { get; }
    /// <summary>Gets the unsigned 32-bit flow identifier associated with this message.</summary>
    public uint FlowId { get; }
    /// <summary>Gets the unsigned 16-bit identifier for correlating messages within a flow.</summary>
    public ushort MessageId { get; }
    /// <summary>Gets the unsigned 16-bit status code.</summary>
    public ushort StatusCode { get; }
    /// <summary>Gets the ASCII traceparent value, or an empty string when absent.</summary>
    public string TraceParent { get; }
    /// <summary>Gets the nonempty ASCII target.</summary>
    public string Target { get; }
    /// <summary>Gets the authorization value, which may contain sensitive data.</summary>
    public string Authorization { get; }
    /// <summary>Gets custom headers with case-insensitive ASCII key lookup.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }
    /// <summary>Gets the payload descriptors in wire order.</summary>
    public IReadOnlyList<PayloadDescriptor> Payloads { get; }
}

/// <summary>Describes one payload in the message header.</summary>
/// <param name="Name">The case-sensitive payload name.</param>
/// <param name="ContentType">The content type, possibly empty except for arguments.</param>
public sealed record PayloadDescriptor(string Name, string ContentType);
