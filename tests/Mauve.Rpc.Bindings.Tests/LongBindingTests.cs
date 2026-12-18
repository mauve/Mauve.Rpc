using Mauve.Rpc.BindingContracts;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Bindings.Tests;

[TestClass]
public sealed class LongBindingTests
{
    public TestContext TestContext { get; set; }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task ProgressIsOrderedAndCompletionFollowsAcceptedNotifications()
    {
        using var timeout = Timeout();
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token);
        pair.Second.BindInterface<ISampleService>(new SampleService());
        ISampleService proxy = await pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token);
        await using RpcCall<int, int> call = await proxy.WorkAsync(0, timeout.Token);
        var progress = new List<int>();
        await foreach (int value in call.Progress.WithCancellation(timeout.Token))
        {
            progress.Add(value);
        }

        Assert.AreSequenceEqual(new[] { 1, 2 }, progress);
        Assert.AreEqual(3, await call.Completion.WaitAsync(timeout.Token));
        await using IAsyncEnumerator<int> secondReader = call.Progress.GetAsyncEnumerator(timeout.Token);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await secondReader.MoveNextAsync());
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task AcceptedCancellationDoesNotForceFailureWhenImplementationIgnoresIt()
    {
        using var timeout = Timeout();
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token);
        var service = new SampleService();
        pair.Second.BindInterface<ISampleService>(service);
        ISampleService proxy = await pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token);
        await using RpcCall<int, int> call = await proxy.WorkAsync(4, timeout.Token);
        await service.Entered.Task.WaitAsync(timeout.Token);
        try
        {
            RpcCancelResult cancel = await call.CancelAsync(timeout.Token);
            Assert.AreEqual((ushort)201, cancel.Response!.StatusCode);
            await service.CancelObserved.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            service.Release.TrySetResult();
        }

        Assert.AreEqual(7, await call.Completion.WaitAsync(timeout.Token));
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task LocalWaitCancellationDoesNotCancelRemoteWorkButExplicitCancelEndsWith499()
    {
        using var timeout = Timeout();
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token);
        var service = new SampleService();
        pair.Second.BindInterface<ISampleService>(service);
        ISampleService proxy = await pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token);
        await using RpcCall<int, int> call = await proxy.WorkAsync(1, timeout.Token);
        await service.Entered.Task.WaitAsync(timeout.Token);
        using var local = new CancellationTokenSource();
        await local.CancelAsync();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => call.Completion.WaitAsync(local.Token));
        Assert.IsFalse(service.CancelObserved.Task.IsCompleted);
        RpcCancelResult cancel = await call.CancelAsync(timeout.Token);
        Assert.IsFalse(cancel.Cancelled);
        Assert.AreEqual((ushort)201, cancel.Response!.StatusCode);
        await service.CancelObserved.Task.WaitAsync(timeout.Token);
        service.Release.TrySetResult();
        RpcRemoteException error = await Assert.ThrowsExactlyAsync<RpcRemoteException>(() => call.Completion.WaitAsync(timeout.Token));
        Assert.AreEqual((ushort)499, error.StatusCode);
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task OverflowFaultsOnlyItsCall()
    {
        using var timeout = Timeout();
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token, new RpcOptions { NotificationQueueCapacity = 1 });
        pair.Second.BindInterface<ISampleService>(new SampleService());
        ISampleService proxy = await pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token);
        await using RpcCall<int, int> call = await proxy.WorkAsync(3, timeout.Token);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => call.Completion.WaitAsync(timeout.Token));
        Assert.AreEqual("2:alive:1", await proxy.CombineAsync(2, "alive", 1f, timeout.Token));
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task DisposalDoesNotCancelOrReleaseSlotBeforeRemoteFinal()
    {
        using var timeout = Timeout();
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token, new RpcOptions { MaxInFlightRequests = 1 });
        var service = new SampleService();
        pair.Second.BindInterface<ISampleService>(service);
        ISampleService proxy = await pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token);
        RpcCall<int, int> call = await proxy.WorkAsync(2, timeout.Token);
        await service.Entered.Task.WaitAsync(timeout.Token);
        await call.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => call.Completion.WaitAsync(timeout.Token));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => proxy.PingAsync(timeout.Token).AsTask());
        Assert.IsFalse(service.CancelObserved.Task.IsCompleted);
        service.Release.TrySetResult();
        await service.Finished.Task.WaitAsync(timeout.Token);
        Assert.IsFalse(service.CancelObserved.Task.IsCompleted);
        while (true)
        {
            try
            {
                await proxy.PingAsync(timeout.Token);
                break;
            }
            catch (InvalidOperationException)
            {
                await Task.Delay(10, timeout.Token);
            }
        }

        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task DisconnectSettlesOutstandingHandle()
    {
        using var timeout = Timeout();
        var pair = await BindingTests.Pair.CreateAsync(timeout.Token);
        var service = new SampleService();
        pair.Second.BindInterface<ISampleService>(service);
        ISampleService proxy = await pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token);
        await using RpcCall<int, int> call = await proxy.WorkAsync(2, timeout.Token);
        await service.Entered.Task.WaitAsync(timeout.Token);
        await pair.Second.DisposeAsync();
        Exception error = await Assert.ThrowsAsync<Exception>(() => call.Completion.WaitAsync(timeout.Token));
        Assert.IsTrue(error is IOException or ObjectDisposedException or OperationCanceledException);
        Assert.IsFalse(timeout.IsCancellationRequested);
        await Assert.ThrowsAsync<IOException>(async () => await pair.First.DisposeAsync());
    }

    private CancellationTokenSource Timeout()
    {
        var result = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        result.CancelAfter(TimeSpan.FromSeconds(15));
        return result;
    }
}
