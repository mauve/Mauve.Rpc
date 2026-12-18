using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;

namespace Mauve.Rpc;

/// <summary>A convenience name for a locally established, fully bidirectional session.</summary>
/// <remarks>Connection origin does not restrict which peer may send requests.</remarks>
public sealed class RpcClient(
    ITransportConnection connection,
    RpcOptions? options = null,
    IArgumentSerializer? serializer = null,
    RpcRequestFlowHandlerAsync? onRequestFlowAsync = null,
    Action<Exception>? onError = null,
    Func<Message, Message, RpcRespondAsync, CancellationToken, Task>? onCancelAsync = null)
    : RpcSession(connection, options, serializer, onRequestFlowAsync, onError, onCancelAsync);
