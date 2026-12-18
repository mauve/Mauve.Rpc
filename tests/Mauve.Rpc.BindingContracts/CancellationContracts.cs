using Mauve.Rpc.Bindings;

namespace Mauve.Rpc.BindingContracts;

[RpcInterface("mauve.tests.cancellation", version: 1)]
public interface ICancellationService
{
    Task<RpcCall<int, int>> WorkAsync(int value, CancellationToken cancellationToken);
}
