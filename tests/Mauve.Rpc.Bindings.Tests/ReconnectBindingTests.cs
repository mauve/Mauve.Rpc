using System.Collections.Concurrent;
using System.Threading.Channels;
using Mauve.Rpc.BindingContracts;
using Mauve.Rpc.Transport.Tcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Bindings.Tests;

[TestClass]
public sealed class ReconnectBindingTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0005/FEAT-0005-009")]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-009")]
    public async Task OldProxiesAndExportsExpireButFreshBindingsWorkInBothDirections()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var accepted = Channel.CreateUnbounded<RpcSession>();
        var initialized = Channel.CreateUnbounded<RpcSession>();
        var errors = new ConcurrentQueue<Exception>();
        var listenerFactory = new RpcSessionFactory(new TcpTransportFactory())
        {
            OnError = errors.Enqueue,
            OnConnectedAsync = (session, _) =>
            {
                session.BindInterface<ICounterFactory>(new CounterFactory());
                session.BindInterface<ISampleService>(new SampleService());
                accepted.Writer.TryWrite(session);
                return Task.CompletedTask;
            }
        };
        await using var listener = listenerFactory.Listen(new Uri("tcp://127.0.0.1:0/"));
        var factory = new RpcSessionFactory(new TcpTransportFactory())
        {
            Reconnect = new RpcReconnectOptions { InitialDelay = TimeSpan.FromMilliseconds(2), MaxDelay = TimeSpan.FromMilliseconds(4) },
            OnError = errors.Enqueue,
            OnConnectedAsync = (session, _) =>
            {
                session.BindInterface<ISampleService>(new SampleService());
                initialized.Writer.TryWrite(session);
                return Task.CompletedTask;
            }
        };
        await using var session = await factory.ConnectAsync(listener.Endpoint, timeout.Token);
        Assert.AreSame(session, await initialized.Reader.ReadAsync(timeout.Token));
        RpcSession firstPeer = await accepted.Reader.ReadAsync(timeout.Token);
        ICounterFactory oldFactory = await session.QueryInterfaceAsync<ICounterFactory>(timeout.Token);
        ICounter oldCounter = await oldFactory.CreateAsync(10, timeout.Token);
        Assert.AreEqual(11, await oldCounter.NextAsync(1, timeout.Token));
        await firstPeer.DisposeAsync();
        Assert.AreSame(session, await initialized.Reader.ReadAsync(timeout.Token));
        RpcSession newPeer = await accepted.Reader.ReadAsync(timeout.Token);
        while (session.State != RpcSessionState.Ready || newPeer.State != RpcSessionState.Ready)
        {
            await Task.Delay(1, timeout.Token);
        }
        await Assert.ThrowsAsync<IOException>(() => oldFactory.CreateAsync(0, timeout.Token));
        await Assert.ThrowsAsync<IOException>(() => oldCounter.NextAsync(1, timeout.Token));
        ICounterFactory fresh = await session.QueryInterfaceAsync<ICounterFactory>(timeout.Token);
        Assert.AreEqual(1, await (await fresh.CreateAsync(0, timeout.Token)).NextAsync(1, timeout.Token));
        ISampleService reverse = await newPeer.QueryInterfaceAsync<ISampleService>(timeout.Token);
        Assert.AreEqual(6, await reverse.DoThingAsync(1, "abc", 2, timeout.Token));
        Assert.IsFalse(session.Completion.IsCompleted);
        Assert.IsEmpty(errors);
    }
}
