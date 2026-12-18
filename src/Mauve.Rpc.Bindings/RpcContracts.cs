using System.ComponentModel;
using Mauve.Rpc.Protocol;

namespace Mauve.Rpc;

[AttributeUsage(AttributeTargets.Interface)]
public sealed class RpcInterfaceAttribute(string id, int version = 1) : Attribute
{
    public string Id { get; } = id;
    public int Version { get; } = version;
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class RpcDataContractAttribute : Attribute;

[AttributeUsage(AttributeTargets.Property)]
public sealed class RpcMemberAttribute(int id) : Attribute
{
    public int Id { get; } = id;
}

/// <summary>Metadata sent during negotiation and all calls through the returned proxy.</summary>
public sealed record RpcBindingOptions
{
    public string Authorization { get; init; } = "";
    public ReadOnlyMemory<byte> TraceParent { get; init; } = new byte[26];
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    internal RpcBindingOptions Snapshot()
    {
        ArgumentNullException.ThrowIfNull(Authorization);
        ArgumentNullException.ThrowIfNull(Headers);
        if (TraceParent.Length != 26)
        {
            throw new ArgumentException("Binding trace context must contain 26 bytes.", nameof(TraceParent));
        }

        return this with { TraceParent = TraceParent.ToArray(), Headers = [.. Headers] };
    }
}

public class RpcRemoteException(ushort statusCode, string message) : Exception(message)
{
    public ushort StatusCode { get; } = statusCode;
}

public sealed class RpcInterfaceNotSupportedException(string id, int version, ushort statusCode)
    : RpcRemoteException(statusCode, $"RPC interface '{id}' version {version} was not negotiated (status {statusCode}).")
{
    public string InterfaceId { get; } = id;
    public int Version { get; } = version;
}

/// <summary>A malformed typed argument envelope. Implementation exceptions are not argument errors.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RpcArgumentException(string message, Exception innerException) : Exception(message, innerException);

/// <summary>Compile-time generated contract metadata. Not intended for hand-written dispatch.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class RpcInterfaceDescriptor<T> where T : class
{
    protected RpcInterfaceDescriptor(string id, int version, string schemaHex, params string[] methods)
    {
        RpcBindings.ValidateIdentity(id, version);
        Id = id;
        Version = version;
        Schema = Convert.FromHexString(schemaHex);
        if (Schema.Length != 32 || methods.Length == 0 || methods.Distinct(StringComparer.Ordinal).Count() != methods.Length ||
            methods.Any(method => string.IsNullOrEmpty(method) || method.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')))
        {
            throw new ArgumentException("Invalid generated RPC descriptor.");
        }

        Methods = new HashSet<string>(methods, StringComparer.Ordinal);
    }

    public string Id { get; }
    public int Version { get; }
    internal byte[] Schema { get; }
    internal HashSet<string> Methods { get; }
    public abstract T CreateProxy(RpcSession session, string target, RpcBindingOptions options);
    public abstract Task DispatchAsync(T implementation, string method, RpcIncomingRequestFlow flow,
        RpcBindingContext context, CancellationToken cancellationToken);
}

/// <summary>Per-incoming-call resources used by generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RpcBindingContext : IDisposable
{
    private readonly CancellationTokenSource cancellation;
    private readonly Lock sync = new();
    private readonly CancellationToken token;
    private bool disposed;
    internal bool CancellationRequested { get; private set; }

    internal RpcBindingContext(RpcSession session, CancellationToken cancellationToken)
    {
        MaxBytes = session.Options.MessageLimits.MaxPayloadBytes;
        LifetimeToken = cancellationToken;
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        token = cancellation.Token;
    }

    public CancellationToken CancellationToken => token;
    internal int MaxBytes { get; }
    internal CancellationToken LifetimeToken { get; }
    public RpcCborReader ReadArguments(Message request) => RpcGenerated.Read(request, MaxBytes);

    internal bool RequestCancellation()
    {
        lock (sync)
        {
            if (!disposed)
            {
                CancellationRequested = true;
                cancellation.Cancel();
                return true;
            }

            return false;
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            cancellation.Dispose();
        }
    }
}
