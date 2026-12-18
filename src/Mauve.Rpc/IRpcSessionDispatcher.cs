using Mauve.Rpc.Protocol;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Mauve.Rpc.Bindings")]

namespace Mauve.Rpc;

internal interface IRpcSessionDispatcher
{
    Task<bool> TryHandleAsync(RpcIncomingRequestFlow flow, CancellationToken cancellationToken);
    Task<bool> TryCancelAsync(Message request, Message cancellation, RpcRespondAsync respond, CancellationToken cancellationToken);
}
