using System.Buffers;
using System.Collections.Concurrent;
using System.Formats.Cbor;
using Mauve.Rpc.BindingContracts;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Bindings.Tests;

[TestClass]
public sealed class BindingTests
{
    public TestContext TestContext { get; set; }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-002")]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-003")]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-004")]
    public async Task CrossAssemblyContractsRoundTripAndReenterInBothDirections()
    {
        using var timeout = Timeout();
        await using var pair = await Pair.CreateAsync(timeout.Token);
        var first = new SampleService();
        var second = new SampleService();
        pair.First.BindInterface<ISampleService>(first);
        pair.Second.BindInterface<ISampleService>(second);
        ISampleService[] proxies = await Task.WhenAll(pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token),
            pair.Second.QueryInterfaceAsync<ISampleService>(timeout.Token));
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Reverse = async (value, token) =>
        {
            firstEntered.TrySetResult();
            await release.Task.WaitAsync(token);
            return value + 1;
        };
        second.Reverse = async (value, token) =>
        {
            secondEntered.TrySetResult();
            await release.Task.WaitAsync(token);
            return await proxies[1].ReverseAsync(value, token) + 10;
        };

        Task<int> forward = proxies[0].ReverseAsync(4, timeout.Token);
        Task<int> reverse = proxies[1].ReverseAsync(6, timeout.Token);
        await Task.WhenAll(firstEntered.Task, secondEntered.Task).WaitAsync(timeout.Token);
        uint firstId = pair.FirstSent.First(item => item.Target.EndsWith("/ReverseAsync", StringComparison.Ordinal)).Id;
        uint secondId = pair.SecondSent.First(item => item.Target.EndsWith("/ReverseAsync", StringComparison.Ordinal)).Id;
        Assert.AreEqual(firstId, secondId);
        release.SetResult();
        Assert.AreEqual(15, await forward.WaitAsync(timeout.Token));
        Assert.AreEqual(7, await reverse.WaitAsync(timeout.Token));
        Assert.AreEqual(22, await proxies[0].DoThingAsync(17, "abc", 2f, timeout.Token));
        Assert.AreEqual("17:abc:1.5", await proxies[0].CombineAsync(17, "abc", 1.5f, timeout.Token));
        var value = new SampleDto { Child = new SampleChild { Name = null }, Values = [1, null, -2],
            Kind = SampleKind.Second, Bytes = [0, 1, 255] };
        SampleDto result = await proxies[0].EchoAsync(value, timeout.Token);
        Assert.IsNotNull(result.Child);
        Assert.IsNull(result.Child.Name);
        Assert.AreSequenceEqual(value.Values, result.Values);
        Assert.AreEqual(value.Kind, result.Kind);
        Assert.AreSequenceEqual(value.Bytes, result.Bytes);
        await proxies[0].PingAsync(timeout.Token);
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-001")]
    public async Task EachQueryUsesBuiltinAndSnapshotsMetadataWhileRawFallbackRemainsAvailable()
    {
        using var timeout = Timeout();
        await using var pair = await Pair.CreateAsync(timeout.Token);
        var seen = new ConcurrentQueue<(string Target, string Auth, string Header, string Trace)>();
        pair.Second.OnRequestFlowAsync = async (flow, token) =>
        {
            Message request = flow.Request;
            seen.Enqueue((request.Target, request.Authorization, request.Headers.GetValueOrDefault("x-test", ""), request.TraceParent));
            if (request.Target == "/builtin/0/queryinterface")
            {
                var reader = new CborReader(request.Payloads[0].Content.ToArray());
                Assert.AreEqual(3, reader.ReadStartMap());
                Assert.AreEqual("id", reader.ReadTextString());
                string id = reader.ReadTextString();
                Assert.AreEqual("version", reader.ReadTextString());
                int version = reader.ReadInt32();
                Assert.AreEqual("schema", reader.ReadTextString());
                byte[] schema = reader.ReadByteString();
                reader.ReadEndMap();
                Assert.AreEqual(0, reader.BytesRemaining);
                Assert.AreEqual("mauve.tests.bindings", id);
                Assert.AreEqual(1, version);
                Assert.HasCount(32, schema);
                var writer = new CborWriter();
                writer.WriteStartMap(4);
                writer.WriteTextString("id"); writer.WriteTextString(id);
                writer.WriteTextString("version"); writer.WriteInt32(version);
                writer.WriteTextString("schema"); writer.WriteByteString(schema);
                writer.WriteTextString("target"); writer.WriteTextString("/custom/1");
                writer.WriteEndMap();
                await flow.RespondAsync(200, [Arguments(writer.Encode())], [], token);
            }
            else if (request.Target == "/custom/1/PingAsync")
            {
                await flow.RespondAsync(200, [Arguments([0xf6])], [], token);
            }
            else
            {
                await flow.RespondAsync(204, [], [], token);
            }
        };
        const string trace = "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01";
        var headers = new List<KeyValuePair<string, string>> { new("x-test", "original") };
        var options = new RpcBindingOptions { Authorization = "auth", Headers = headers, TraceParent = trace };
        ISampleService proxy = await pair.First.QueryInterfaceAsync<ISampleService>(options, timeout.Token);
        headers[0] = new("x-test", "changed");
        await proxy.PingAsync(timeout.Token);
        await pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token);
        Message raw = await Request(pair.First, "/raw", [0xf6], timeout.Token);
        Assert.AreEqual((ushort)204, raw.StatusCode);
        var calls = seen.ToArray();
        Assert.HasCount(4, calls);
        Assert.AreEqual(2, calls.Count(call => call.Target == "/builtin/0/queryinterface"));
        Assert.AreEqual(("/custom/1/PingAsync", "auth", "original", trace), calls[1]);
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [DataRow((ushort)404)]
    [DataRow((ushort)409)]
    [DataRow((ushort)501)]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-001")]
    public async Task UnsupportedPeerStatusesProduceSpecificException(ushort status)
    {
        using var timeout = Timeout();
        await using var pair = await Pair.CreateAsync(timeout.Token);
        pair.Second.OnRequestFlowAsync = (flow, token) => flow.RespondAsync(status, [], [], token);
        RpcInterfaceNotSupportedException error = await Assert.ThrowsExactlyAsync<RpcInterfaceNotSupportedException>(
            () => pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token));
        Assert.AreEqual(status, error.StatusCode);
        Assert.AreEqual("mauve.tests.bindings", error.InterfaceId);
        Assert.AreEqual(1, error.Version);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-001")]
    public async Task MalformedSuccessAndMissingLocalMetadataFailClosed()
    {
        using var timeout = Timeout();
        await using var pair = await Pair.CreateAsync(timeout.Token);
        int requests = 0;
        pair.Second.OnRequestFlowAsync = async (flow, token) =>
        {
            Interlocked.Increment(ref requests);
            await flow.RespondAsync(200, [Arguments([0xa0])], [], token);
        };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pair.First.QueryInterfaceAsync<IUnregistered>(timeout.Token));
        Assert.AreEqual(0, Volatile.Read(ref requests));
        await Assert.ThrowsExactlyAsync<FormatException>(() => pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token));
        Assert.AreEqual(1, Volatile.Read(ref requests));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-001")]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-003")]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-004")]
    public async Task BadSchemaAndArgumentsAreRejectedAndImplementationErrorsAreObserved()
    {
        using var timeout = Timeout();
        await using var pair = await Pair.CreateAsync(timeout.Token);
        var service = new SampleService();
        pair.Second.BindInterface<ISampleService>(service);
        var writer = new CborWriter();
        writer.WriteStartMap(3);
        writer.WriteTextString("id"); writer.WriteTextString("mauve.tests.bindings");
        writer.WriteTextString("version"); writer.WriteInt32(1);
        writer.WriteTextString("schema"); writer.WriteByteString(new byte[32]);
        writer.WriteEndMap();
        Message mismatch = await Request(pair.First, "/builtin/0/queryinterface", writer.Encode(), timeout.Token);
        Assert.AreEqual((ushort)409, mismatch.StatusCode);
        Message malformed = await Request(pair.First, "/interfaces/mauve.tests.bindings/1/CombineAsync", [0x80], timeout.Token);
        Assert.AreEqual((ushort)400, malformed.StatusCode);
        Assert.AreEqual(0, service.CombineCalls);
        ISampleService proxy = await pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token);
        RpcRemoteException error = await Assert.ThrowsExactlyAsync<RpcRemoteException>(() => proxy.FailAsync(timeout.Token));
        Assert.AreEqual((ushort)500, error.StatusCode);
        Assert.IsTrue(pair.Errors.TryDequeue(out Exception? observed));
        Assert.IsInstanceOfType<InvalidOperationException>(observed);
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-003")]
    public async Task PayloadBudgetAcceptsExactBoundaryAndRejectsOversizedValuesBeforeSend()
    {
        using var timeout = Timeout();
        var limits = new MessageReaderLimits(16 * 1024, 4096, 16, 250);
        await using var pair = await Pair.CreateAsync(timeout.Token, new RpcOptions { MessageLimits = limits });
        var service = new SampleService();
        pair.Second.BindInterface<ISampleService>(service);
        ISampleService proxy = await pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token);
        var value = new SampleDto { Kind = SampleKind.First, Bytes = new byte[239] };
        SampleDto result = await proxy.EchoAsync(value, timeout.Token);
        Assert.HasCount(239, result.Bytes);
        value.Bytes = new byte[240];
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => proxy.EchoAsync(value, timeout.Token).AsTask());
        value.Bytes = [];
        value.Values = [.. Enumerable.Repeat<int?>(1, 65_537)];
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => proxy.EchoAsync(value, timeout.Token).AsTask());
        Assert.AreEqual(1, service.EchoCalls);
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [DataRow("duplicate")]
    [DataRow("missing")]
    [DataRow("unknown")]
    [DataRow("nonnull")]
    [DataRow("overflow")]
    [DataRow("trailing")]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-003")]
    public async Task MalformedDtoArgumentsAreRejectedBeforeInvocation(string malformed)
    {
        using var timeout = Timeout();
        await using var pair = await Pair.CreateAsync(timeout.Token);
        var service = new SampleService();
        pair.Second.BindInterface<ISampleService>(service);
        var writer = new CborWriter(CborConformanceMode.Lax);
        writer.WriteStartArray(1);
        writer.WriteStartMap(malformed == "missing" ? 3 : 4);
        writer.WriteInt32(1); writer.WriteNull();
        writer.WriteInt32(2);
        if (malformed == "nonnull")
        {
            writer.WriteNull();
        }
        else
        {
            writer.WriteStartArray(0); writer.WriteEndArray();
        }

        writer.WriteInt32(3);
        writer.WriteInt64(malformed == "overflow" ? (long)int.MaxValue + 1 : 1);
        if (malformed != "missing")
        {
            writer.WriteInt32(malformed == "duplicate" ? 3 : malformed == "unknown" ? 5 : 4);
            writer.WriteByteString([]);
        }

        writer.WriteEndMap();
        writer.WriteEndArray();
        byte[] arguments = writer.Encode();
        if (malformed == "trailing")
        {
            arguments = [.. arguments, 0];
        }

        Message response = await Request(pair.First, "/interfaces/mauve.tests.bindings/1/EchoAsync", arguments, timeout.Token);
        Assert.AreEqual((ushort)400, response.StatusCode);
        Assert.AreEqual(0, service.EchoCalls);
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-003")]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task MalformedResultOrProgressFaultsOnlyItsTypedCall(bool progress)
    {
        using var timeout = Timeout();
        await using var pair = await Pair.CreateAsync(timeout.Token);
        pair.Second.OnRequestFlowAsync = async (flow, token) =>
        {
            if (flow.Request.Target == "/bad" && progress)
            {
                await flow.NotifyAsync(0, [Arguments([0x61, 0x78])], [], token);
            }

            byte[] result = flow.Request.Target == "/bad" && !progress ? [0x61, 0x78] : [1];
            await flow.RespondAsync(200, [Arguments(result)], [], token);
        };
        var options = new RpcBindingOptions();
        Task<int> completion;
        RpcCall<int, int>? call = null;
        if (progress)
        {
            call = await RpcGenerated.StartAsync<int, int>(pair.First, "/bad", options,
                static writer => writer.WriteNull(), static reader => reader.ReadInt32(),
                static reader => reader.ReadInt32(), timeout.Token);
            completion = call.Completion;
        }
        else
        {
            completion = RpcGenerated.InvokeAsync(pair.First, "/bad", options,
                static writer => writer.WriteNull(), static reader => reader.ReadInt32(), timeout.Token);
        }

        Exception error = await Assert.ThrowsAsync<Exception>(() => completion.WaitAsync(timeout.Token));
        Assert.IsTrue(error is InvalidOperationException or CborContentException or FormatException);
        Assert.AreEqual(1, await RpcGenerated.InvokeAsync(pair.First, "/good", options,
            static writer => writer.WriteNull(), static reader => reader.ReadInt32(), timeout.Token));
        if (call is not null)
        {
            await call.DisposeAsync();
        }

        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-004")]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-005")]
    public async Task BoundReceiverRetainsRawRequestAndCancellationFallbacks()
    {
        using var timeout = Timeout();
        await using var pair = await Pair.CreateAsync(timeout.Token);
        pair.Second.BindInterface<ISampleService>(new SampleService());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int rawCancels = 0;
        pair.Second.OnRequestFlowAsync = async (flow, token) =>
        {
            Assert.AreEqual("/raw", flow.Request.Target);
            entered.SetResult();
            await released.Task.WaitAsync(token);
            await flow.RespondAsync(200, [Arguments([7])], [], token);
        };
        pair.Second.OnCancelAsync = async (request, cancel, respond, token) =>
        {
            Assert.AreEqual("/raw", request.Target);
            Assert.AreEqual(MessageType.Cancel, cancel.MessageType);
            Interlocked.Increment(ref rawCancels);
            await respond(201, [], [], token);
            released.TrySetResult();
        };
        ISampleService proxy = await pair.First.QueryInterfaceAsync<ISampleService>(timeout.Token);
        RpcRequestFlow raw = await pair.First.StartRequestAsync("/raw", "", "", [],
            ReadOnlyMemory<byte>.Empty, [], null, cancellationToken: timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        Assert.AreEqual(7, await proxy.DoThingAsync(2, "abc", 2f, timeout.Token));
        RpcCancelResult cancel = await raw.CancelAsync(default, [], timeout.Token);
        Assert.AreEqual((ushort)201, cancel.Response!.StatusCode);
        Message result = await raw.Response.WaitAsync(timeout.Token);
        Assert.AreEqual((ushort)200, result.StatusCode);
        Assert.AreEqual(1, rawCancels);
        Assert.IsEmpty(pair.Errors);
    }

    private interface IUnregistered;

    private static Payload Arguments(byte[] bytes) => new("arguments", "cbor", new ReadOnlySequence<byte>(bytes));

    internal static Task<Message> Request(RpcSession session, string target, byte[] arguments, CancellationToken token) =>
        session.Request(target, "", "", [], new ReadOnlyMemory<byte>(arguments), [], token);

    private CancellationTokenSource Timeout()
    {
        var result = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        result.CancelAfter(TimeSpan.FromSeconds(15));
        return result;
    }

    internal sealed class Pair(RpcSession first, RpcSession second, ConcurrentQueue<Exception> errors,
        ConcurrentQueue<(string Target, uint Id)> firstSent, ConcurrentQueue<(string Target, uint Id)> secondSent) : IAsyncDisposable
    {
        public RpcSession First { get; } = first;
        public RpcSession Second { get; } = second;
        public ConcurrentQueue<Exception> Errors { get; } = errors;
        public ConcurrentQueue<(string Target, uint Id)> FirstSent { get; } = firstSent;
        public ConcurrentQueue<(string Target, uint Id)> SecondSent { get; } = secondSent;

        public static async Task<Pair> CreateAsync(CancellationToken token, RpcOptions? options = null,
            Func<ITransportConnection, ITransportConnection>? wrapSecond = null)
        {
            await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
            ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: token);
            ITransportConnection acceptor = await listener.AcceptAsync(token);
            var errors = new ConcurrentQueue<Exception>();
            var firstSent = new ConcurrentQueue<(string Target, uint Id)>();
            var secondSent = new ConcurrentQueue<(string Target, uint Id)>();
            ITransportConnection second = new ObservedTransport(acceptor, secondSent);
            if (wrapSecond is not null)
            {
                second = wrapSecond(second);
            }

            return new Pair(new RpcSession(new ObservedTransport(connector, firstSent), options, onError: errors.Enqueue),
                new RpcSession(second, options, onError: errors.Enqueue),
                errors, firstSent, secondSent);
        }

        public async ValueTask DisposeAsync()
        {
            await First.DisposeAsync();
            await Second.DisposeAsync();
        }
    }

    private sealed class ObservedTransport(ITransportConnection inner, ConcurrentQueue<(string Target, uint Id)> sent)
        : ITransportConnection
    {
        public ValueTask<ReadOnlyMemory<byte>?> ReceiveAsync(CancellationToken cancellationToken) => inner.ReceiveAsync(cancellationToken);

        public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            Message message = new MessageReader(new RpcOptions().MessageLimits).Read(frame);
            if (message.MessageType == MessageType.Request)
            {
                sent.Enqueue((message.Target, message.FlowId));
            }

            return inner.SendAsync(frame, cancellationToken);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
