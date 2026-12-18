using Mauve.Rpc.Bindings;

namespace Mauve.Rpc.BindingContracts;

public enum SampleKind
{
    First = 1,
    Second = 2
}

[RpcDataContract]
public sealed class SampleChild
{
    [RpcMember(1)]
    public string? Name { get; set; }
}

[RpcDataContract]
public sealed class SampleDto
{
    [RpcMember(1)]
    public SampleChild? Child { get; set; }
    [RpcMember(2)]
    public List<int?> Values { get; set; } = [];
    [RpcMember(3)]
    public SampleKind Kind { get; set; }
    [RpcMember(4)]
    public byte[] Bytes { get; set; } = [];
}

[RpcInterface("mauve.tests.bindings", version: 1)]
public interface ISampleService
{
    Task<int> DoThingAsync(int a, string b, float c, CancellationToken cancellationToken);
    Task<string> CombineAsync(int number, string text, float fraction, CancellationToken cancellationToken);
    ValueTask<SampleDto> EchoAsync(SampleDto value, CancellationToken cancellationToken);
    ValueTask PingAsync(CancellationToken cancellationToken);
    Task<int> ReverseAsync(int value, CancellationToken cancellationToken);
    Task<int> FailAsync(CancellationToken cancellationToken);
    Task<RpcCall<int, int>> WorkAsync(int mode, CancellationToken cancellationToken);
}

public sealed class SampleService : ISampleService
{
    public Func<int, CancellationToken, Task<int>>? Reverse { get; set; }
    public TaskCompletionSource Entered { get; } = Signal();
    public TaskCompletionSource Release { get; } = Signal();
    public TaskCompletionSource CancelObserved { get; } = Signal();
    public TaskCompletionSource Finished { get; } = Signal();
    public int CombineCalls;
    public int EchoCalls;

    public Task<int> DoThingAsync(int a, string b, float c, CancellationToken cancellationToken) =>
        Task.FromResult(a + b.Length + (int)c);

    public Task<string> CombineAsync(int number, string text, float fraction, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref CombineCalls);
        return Task.FromResult(FormattableString.Invariant($"{number}:{text}:{fraction}"));
    }

    public ValueTask<SampleDto> EchoAsync(SampleDto value, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref EchoCalls);
        return ValueTask.FromResult(value);
    }
    public ValueTask PingAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
    public Task<int> ReverseAsync(int value, CancellationToken cancellationToken) =>
        Reverse is null ? Task.FromResult(value + 1) : Reverse(value, cancellationToken);
    public Task<int> FailAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("fixture failure");

    public Task<RpcCall<int, int>> WorkAsync(int mode, CancellationToken cancellationToken) =>
        Task.FromResult(RpcCall.Run<int, int>(async context =>
        {
            if (mode == 0)
            {
                await context.ReportAsync(1);
                await context.ReportAsync(2);
                return 3;
            }

            if (mode == 3)
            {
                for (int i = 0; i < 100; i++)
                {
                    await context.ReportAsync(i);
                }

                return 100;
            }

            Entered.TrySetResult();
            if (mode == 1)
            {
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
                }
                catch (OperationCanceledException)
                {
                    CancelObserved.TrySetResult();
                    await Release.Task;
                    throw;
                }
            }
            else if (mode == 4)
            {
                using CancellationTokenRegistration registration = context.CancellationToken.Register(() => CancelObserved.TrySetResult());
                await Release.Task;
            }
            else
            {
                try
                {
                    await Release.Task.WaitAsync(context.CancellationToken);
                }
                catch (OperationCanceledException)
                {
                    CancelObserved.TrySetResult();
                    throw;
                }
            }

            Finished.TrySetResult();
            return 7;
        }));

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
