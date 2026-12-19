using System.Collections.Concurrent;
using Mauve.Rpc.BindingContracts;
using Mauve.Rpc.Bindings;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;

namespace Mauve.Rpc.Smoke;

internal static class GeneratedBindingSmoke
{
    internal static async Task VerifyAsync(CancellationToken cancellationToken)
    {
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: cancellationToken);
        ITransportConnection acceptor = await listener.AcceptAsync(cancellationToken);
        var errors = new ConcurrentQueue<Exception>();
        await using var first = new RpcSession(connector, onError: errors.Enqueue);
        await using var second = new RpcSession(acceptor, onError: errors.Enqueue);
        var firstService = new SampleService();
        var secondService = new SampleService();
        first.BindInterface<ISampleService>(firstService);
        second.BindInterface<ISampleService>(secondService);
        ISampleService forward = await first.QueryInterfaceAsync<ISampleService>(cancellationToken);
        ISampleService reverse = await second.QueryInterfaceAsync<ISampleService>(cancellationToken);
        secondService.Reverse = async (value, token) => await reverse.ReverseAsync(value, token) + 10;
        Require(await forward.ReverseAsync(4, cancellationToken) == 15, "Reverse typed call failed.");
        Require(await forward.CombineAsync(17, "abc", 1.5f, cancellationToken) == "17:abc:1.5", "Typed call failed.");
        Require(await forward.DoThingAsync(17, "abc", 2f, cancellationToken) == 22, "Integer typed result failed.");
        var input = new SampleDto { Child = new SampleChild { Name = null }, Values = [1, null, -2],
            Kind = SampleKind.Second, Bytes = [0, 1, 255] };
        SampleDto output = await forward.EchoAsync(input, cancellationToken);
        Require(output.Child is not null && output.Child.Name is null && output.Values.SequenceEqual(input.Values) &&
            output.Kind == input.Kind && output.Bytes.SequenceEqual(input.Bytes), "DTO round trip failed.");
        await using (RpcCall<int, int> call = await forward.WorkAsync(0, cancellationToken))
        {
            var progress = new List<int>();
            await foreach (int value in call.Progress.WithCancellation(cancellationToken))
            {
                progress.Add(value);
            }

            Require(progress.SequenceEqual([1, 2]) && await call.Completion.WaitAsync(cancellationToken) == 3,
                "Typed progress failed.");
        }

        await using (RpcCall<int, int> call = await forward.WorkAsync(1, cancellationToken))
        {
            try
            {
                await secondService.Entered.Task.WaitAsync(cancellationToken);
                RpcCancelResult cancel = await call.CancelAsync(cancellationToken);
                Require(!cancel.Cancelled && cancel.Response?.StatusCode == 201, "Typed cancellation was not accepted.");
                await secondService.CancelObserved.Task.WaitAsync(cancellationToken);
            }
            finally
            {
                secondService.Release.TrySetResult();
            }
            try
            {
                await call.Completion.WaitAsync(cancellationToken);
                throw new InvalidOperationException("Cancelled work unexpectedly succeeded.");
            }
            catch (RpcRemoteException error) when (error.StatusCode == 499)
            {
            }
        }

        first.BindInterface<ICounterFactory>(new CounterFactory());
        second.BindInterface<ICounterFactory>(new CounterFactory());
        ICounterFactory factory = await second.QueryInterfaceAsync<ICounterFactory>(cancellationToken);
        ICounter counter = await factory.CreateAsync(10, cancellationToken);
        Require(await counter.NextAsync(1, cancellationToken) == 11, "Interface result call failed.");
        Require(await factory.MaybeCreateAsync(false, cancellationToken) is null, "Null interface result failed.");
        ICounterFactory backward = await first.QueryInterfaceAsync<ICounterFactory>(cancellationToken);
        ICounter reverseCounter = await backward.CreateAsync(-3, cancellationToken);
        Require(await reverseCounter.NextAsync(5, cancellationToken) == 2, "Reverse interface result call failed.");
        await using (RpcCall<ICounter, int> call = await factory.CreateWithProgressAsync(7, cancellationToken))
        {
            Require(await (await call.Completion.WaitAsync(cancellationToken)).NextAsync(1, cancellationToken) == 8,
                "Interface result with progress failed.");
        }

        Require(errors.IsEmpty, "A generated binding handler failed.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
