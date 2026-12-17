using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;

namespace Mauve.Rpc;

/// <summary>A convenience name for a locally established, fully bidirectional session.</summary>
/// <remarks>Connection origin does not restrict which peer may send requests.</remarks>
public sealed class RpcClient(
    ITransportConnection connection,
    RpcOptions? options = null,
    IArgumentSerializer? serializer = null,
    Func<Message, RpcRespondAsync, CancellationToken, Task>? onRequestAsync = null,
    Action<Exception>? onError = null,
    Func<RpcIncomingRequestFlow, CancellationToken, Task>? onRequestFlowAsync = null,
    Func<Message, Message, RpcRespondAsync, CancellationToken, Task>? onCancelAsync = null)
    : RpcSession(connection, options, serializer, onRequestAsync, onError, onRequestFlowAsync, onCancelAsync);
