using System.Collections.ObjectModel;

namespace Mauve.Rpc.Protocol;

/// <summary>A validated header and its payload descriptors.</summary>
/// <remarks>All data in this object is owned and remains valid after the callback returns.</remarks>
public sealed class MessageHeader
{
    internal MessageHeader(int size, MessageType messageType, ushort statusCode, byte[] traceParent,
        string target, string authorization, Dictionary<string, string> headers, List<PayloadDescriptor> payloads)
    {
        Size = size;
        MessageType = messageType;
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
    /// <summary>Gets the status code.</summary>
    public ushort StatusCode { get; }
    /// <summary>Gets an owned copy of the 26-byte trace context.</summary>
    public ReadOnlyMemory<byte> TraceParent { get; }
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
/// <param name="Size">The payload size in bytes.</param>
/// <param name="Name">The case-sensitive payload name.</param>
/// <param name="ContentType">The content type, possibly empty except for arguments.</param>
public sealed record PayloadDescriptor(int Size, string Name, string ContentType);
