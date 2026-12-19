using System.Reflection;
using Mauve.Rpc.BindingContracts;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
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
        try
        {
            await service.Entered.Task.WaitAsync(timeout.Token);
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
        try
        {
            await service.Entered.Task.WaitAsync(timeout.Token);
            using var local = new CancellationTokenSource();
            await local.CancelAsync();
            await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => call.Completion.WaitAsync(local.Token));
            Assert.IsFalse(service.CancelObserved.Task.IsCompleted);
            RpcCancelResult cancel = await call.CancelAsync(timeout.Token);
            Assert.IsFalse(cancel.Cancelled);
            Assert.AreEqual((ushort)201, cancel.Response!.StatusCode);
            await service.CancelObserved.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            service.Release.TrySetResult();
        }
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

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task AcceptedProgressSurvivesCooperativeCancellationWhileItsSendIsQueued()
    {
        using var timeout = Timeout();
        PausedProgressTransport? transport = null;
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token,
            wrapSecond: inner => transport = new PausedProgressTransport(inner));
        Assert.IsNotNull(transport);
        var cancellationObserved = Signal();
        pair.Second.BindInterface<ICancellationService>(new CancellationService(async (value, context) =>
        {
            if (value == 2)
            {
                return 8;
            }

            using CancellationTokenRegistration registration = context.CancellationToken.Register(() => cancellationObserved.TrySetResult());
            await context.ReportAsync(42, timeout.Token);
            context.CancellationToken.ThrowIfCancellationRequested();
            return 7;
        }));
        ICancellationService proxy = await pair.First.QueryInterfaceAsync<ICancellationService>(timeout.Token);
        await using RpcCall<int, int> call = await proxy.WorkAsync(1, timeout.Token);
        Task<RpcCancelResult> cancel;
        try
        {
            await transport.Started.Task.WaitAsync(timeout.Token);
            cancel = call.CancelAsync(timeout.Token);
            await cancellationObserved.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            transport.Release.TrySetResult();
        }

        await using IAsyncEnumerator<int> progress = call.Progress.GetAsyncEnumerator(timeout.Token);
        Assert.IsTrue(await progress.MoveNextAsync());
        Assert.AreEqual(42, progress.Current);
        RpcCancelResult result = await cancel.WaitAsync(timeout.Token);
        Assert.IsTrue(result.Cancelled || result.Response?.StatusCode == 201);
        RpcRemoteException failure = await Assert.ThrowsExactlyAsync<RpcRemoteException>(() => call.Completion.WaitAsync(timeout.Token));
        Assert.AreEqual((ushort)499, failure.StatusCode);
        await using RpcCall<int, int> next = await proxy.WorkAsync(2, timeout.Token);
        Assert.AreEqual(8, await next.Completion.WaitAsync(timeout.Token));
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task RepeatedEarlyCancellationIsRetainedBeforeGeneratedDispatchBegins()
    {
        using var timeout = Timeout();
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token);
        var received = Signal();
        var dispatch = Signal();
        bool invoked = false;
        pair.Second.OnRequestFlowAsync = async (flow, token) =>
        {
            received.TrySetResult();
            await dispatch.Task.WaitAsync(token);
            object dispatcher = typeof(RpcSession).GetProperty("Dispatcher", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(pair.Second)!;
            var handled = (Task<bool>)dispatcher.GetType().GetMethod("TryHandleAsync")!.Invoke(dispatcher, [flow, token])!;
            Assert.IsTrue(await handled);
        };
        RpcRequestFlow call = await pair.First.StartRequestAsync("/interfaces/mauve.tests.cancellation/1/WorkAsync",
            "", "", [], new ReadOnlyMemory<byte>([0x81, 0x01]), [], null, cancellationToken: timeout.Token);
        try
        {
            await received.Task.WaitAsync(timeout.Token);
            pair.Second.BindInterface<ICancellationService>(new CancellationService((_, context) =>
            {
                invoked = true;
                Assert.IsTrue(context.CancellationToken.IsCancellationRequested);
                context.CancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(7);
            }));
            for (int attempt = 0; attempt < 2; attempt++)
            {
                RpcCancelResult cancel = await call.CancelAsync(default, [], timeout.Token);
                Assert.AreEqual((ushort)201, cancel.Response!.StatusCode);
            }

            Assert.IsFalse(invoked);
        }
        finally
        {
            dispatch.TrySetResult();
        }

        Assert.AreEqual((ushort)499, (await call.Response.WaitAsync(timeout.Token)).StatusCode);
        Assert.IsTrue(invoked);
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task CancellationRacingFinalResponseCannotAffectAReusedFlowId()
    {
        using var timeout = Timeout();
        using var releaseCancellation = new ManualResetEventSlim();
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token);
        var entered = Signal();
        var cancelling = Signal();
        var cancelled = Signal();
        var finishFirst = Signal();
        var finishSecond = Signal();
        var secondContext = new TaskCompletionSource<RpcCallContext<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default;
        pair.Second.BindInterface<ICancellationService>(new CancellationService(async (value, context) =>
        {
            if (value == 1)
            {
                registration = context.CancellationToken.Register(() =>
                {
                    cancelling.TrySetResult();
                    releaseCancellation.Wait(timeout.Token);
                    cancelled.TrySetResult();
                });
                entered.TrySetResult();
                await finishFirst.Task.WaitAsync(timeout.Token);
                return 7;
            }

            secondContext.TrySetResult(context);
            await finishSecond.Task.WaitAsync(context.CancellationToken);
            return 8;
        }));
        ICancellationService proxy = await pair.First.QueryInterfaceAsync<ICancellationService>(timeout.Token);
        await using RpcCall<int, int> first = await proxy.WorkAsync(1, timeout.Token);
        uint id = pair.FirstSent.Last().Id;
        try
        {
            await entered.Task.WaitAsync(timeout.Token);
            Task<RpcCancelResult> cancel = first.CancelAsync(timeout.Token);
            await cancelling.Task.WaitAsync(timeout.Token);
            finishFirst.TrySetResult();
            Assert.AreEqual(7, await first.Completion.WaitAsync(timeout.Token));
            Assert.IsTrue((await cancel.WaitAsync(timeout.Token)).Cancelled);
            object engine = typeof(RpcSession).GetField("current", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pair.First)!;
            engine.GetType().GetField("nextId", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, id);
            await using RpcCall<int, int> second = await proxy.WorkAsync(2, timeout.Token);
            RpcCallContext<int> context = await secondContext.Task.WaitAsync(timeout.Token);
            Assert.AreEqual(id, pair.FirstSent.Last().Id);
            Assert.IsFalse(context.CancellationToken.IsCancellationRequested);
            releaseCancellation.Set();
            await cancelled.Task.WaitAsync(timeout.Token);
            Assert.IsFalse(context.CancellationToken.IsCancellationRequested);
            finishSecond.TrySetResult();
            Assert.AreEqual(8, await second.Completion.WaitAsync(timeout.Token));
        }
        finally
        {
            finishFirst.TrySetResult();
            finishSecond.TrySetResult();
            releaseCancellation.Set();
            registration.Dispose();
        }

        Assert.IsEmpty(pair.Errors);
    }

    private sealed class CancellationService(Func<int, RpcCallContext<int>, Task<int>> operation) : ICancellationService
    {
        public Task<RpcCall<int, int>> WorkAsync(int value, CancellationToken cancellationToken) =>
            Task.FromResult(RpcCall.Run<int, int>(context => operation(value, context)));
    }

    private sealed class PausedProgressTransport(ITransportConnection inner) : ITransportConnection
    {
        internal TaskCompletionSource Started { get; } = Signal();
        internal TaskCompletionSource Release { get; } = Signal();
        public ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken) => inner.ReceiveAsync(cancellationToken);

        public async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            if (new MessageReader(new RpcOptions().MessageLimits).Read(frame).MessageType == MessageType.Notification)
            {
                Started.TrySetResult();
                try
                {
                    await Release.Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
                {
                    throw new TransportSendCanceledException(error, cancellationToken);
                }
            }

            await inner.SendAsync(frame, cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            Release.TrySetResult();
            return inner.DisposeAsync();
        }
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private CancellationTokenSource Timeout()
    {
        var result = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        result.CancelAfter(TimeSpan.FromSeconds(15));
        return result;
    }

}
