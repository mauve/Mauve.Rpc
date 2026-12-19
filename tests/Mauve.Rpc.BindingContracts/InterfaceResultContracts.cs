using Mauve.Rpc.Bindings;

namespace Mauve.Rpc.BindingContracts;

[RpcInterface("mauve.tests.counter", version: 1)]
public interface ICounter
{
    Task<int> NextAsync(int step, CancellationToken cancellationToken);
}

[RpcInterface("mauve.tests.counters", version: 1)]
public interface ICounterFactory
{
    Task<ICounter> CreateAsync(int start, CancellationToken cancellationToken);
    Task<ICounter?> MaybeCreateAsync(bool create, CancellationToken cancellationToken);
    ValueTask<ICounter> CreateValueAsync(int start);
    Task<RpcCall<ICounter, int>> CreateWithProgressAsync(int start, CancellationToken cancellationToken);
}

public sealed class Counter(int start) : ICounter
{
    private int value = start;
    public Task<int> NextAsync(int step, CancellationToken cancellationToken) => Task.FromResult(Interlocked.Add(ref value, step));
}

public sealed class OffsetCounter(int offset) : ICounter
{
    public Task<int> NextAsync(int step, CancellationToken cancellationToken) => Task.FromResult(step + offset);
}

public sealed class CounterFactory : ICounterFactory
{
    public List<ICounter> Created { get; } = [];

    public Task<ICounter> CreateAsync(int start, CancellationToken cancellationToken)
    {
        ICounter counter = start < 0 ? new OffsetCounter(start) : new Counter(start);
        lock (Created) { Created.Add(counter); }
        return Task.FromResult(counter);
    }

    public Task<ICounter?> MaybeCreateAsync(bool create, CancellationToken cancellationToken) =>
        Task.FromResult<ICounter?>(create ? new Counter(0) : null);

    public ValueTask<ICounter> CreateValueAsync(int start) => new(new Counter(start));

    public Task<RpcCall<ICounter, int>> CreateWithProgressAsync(int start, CancellationToken cancellationToken) =>
        Task.FromResult(RpcCall.Run<ICounter, int>(async context =>
        {
            await context.ReportAsync(start);
            return new Counter(start);
        }));
}
