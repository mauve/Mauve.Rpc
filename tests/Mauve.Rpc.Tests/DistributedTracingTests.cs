using System.Collections.Concurrent;
using System.Diagnostics;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Tests;

[TestClass]
public sealed class DistributedTracingTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-002")]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-005")]
    public async Task AutomaticRequestSendsUsableTraceParentOrEmptyWhenNoContextExists()
    {
        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        await using ITransportConnection acceptor = await listener.AcceptAsync(lifetime.Token);
        var received = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSession(acceptor)
        {
            OnRequestFlowAsync = (flow, token) =>
            {
                Message request = flow.Request;
                RpcRespondAsync respond = flow.RespondAsync;
                received.SetResult(request);
                return respond(200, request.Payloads, [], token);
            }
        };
        await using var client = new RpcSession(connector);

        Message response = await client.Request(
            "/automatic",
            "",
            [],
            ReadOnlyMemory<byte>.Empty,
            [],
            lifetime.Token);

        Message request = await received.Task.WaitAsync(lifetime.Token);
        if (ActivityContext.TryParse(request.TraceParent, null, out ActivityContext context))
        {
            Assert.AreNotEqual(default, context.TraceId);
            Assert.AreNotEqual(default, context.SpanId);
        }
        else
        {
            Assert.AreEqual("", request.TraceParent);
        }

        Assert.AreEqual(request.TraceParent, response.TraceParent);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-001")]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-005")]
    public async Task ExplicitInvalidTraceParentIsPreservedAndEchoed()
    {
        const string invalid = "zz-not-a-valid-w3c-traceparent";
        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        await using ITransportConnection acceptor = await listener.AcceptAsync(lifetime.Token);
        var received = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSession(acceptor)
        {
            OnRequestFlowAsync = (flow, token) =>
            {
                Message request = flow.Request;
                RpcRespondAsync respond = flow.RespondAsync;
                received.SetResult(request);
                return respond(200, [], [], token);
            }
        };
        await using var client = new RpcSession(connector);

        Message response = await client.Request(
            "/explicit", "", invalid, [],
            ReadOnlyMemory<byte>.Empty, [], lifetime.Token);

        Message request = await received.Task.WaitAsync(lifetime.Token);
        Assert.AreEqual(invalid, request.TraceParent);
        Assert.AreEqual(invalid, response.TraceParent);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-002")]
    public async Task TypedAutomaticRequestChecksCancellationBeforeSerialization()
    {
        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        await using ITransportConnection acceptor = await listener.AcceptAsync(lifetime.Token);
        await using var server = new RpcSession(acceptor);
        await using var client = new RpcSession(connector);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        Assert.ThrowsExactly<OperationCanceledException>(() =>
            client.Request(
                "/canceled",
                "",
                [],
                new object(),
                [],
                canceled.Token));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-002")]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-003")]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-004")]
    public async Task AutomaticRequestLinksClientAndServerActivities()
    {
        var activities = new ConcurrentQueue<Activity>();
        var serverParents = new ConcurrentQueue<ActivityContext>();
        using var rpcListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Mauve.Rpc",
            Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
            {
                if (options.Kind == ActivityKind.Server)
                {
                    serverParents.Enqueue(options.Parent);
                }

                return ActivitySamplingResult.AllDataAndRecorded;
            },
        };
        rpcListener.ActivityStopped = activities.Enqueue;
        ActivitySource.AddActivityListener(rpcListener);

        using var ambientSource = new ActivitySource("Mauve.Rpc.Tests.Ambient");
        using var ambientListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Mauve.Rpc.Tests.Ambient",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(ambientListener);

        using Activity? ambient = ambientSource.StartActivity("ambient");
        Assert.IsNotNull(ambient);
        Assert.AreEqual(ActivityIdFormat.W3C, ambient.IdFormat);

        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        await using ITransportConnection acceptor = await listener.AcceptAsync(lifetime.Token);
        var serverActivity = new TaskCompletionSource<Activity?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var receivedRequest = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSession(acceptor)
        {
            OnRequestFlowAsync = (flow, token) =>
            {
                Message request = flow.Request;
                RpcRespondAsync respond = flow.RespondAsync;
                serverActivity.SetResult(Activity.Current);
                receivedRequest.SetResult(request);
                return respond(200, request.Payloads, [], token);
            }
        };
        await using var client = new RpcSession(connector);

        Message response = await client.Request(
            "/automatic",
            "",
            [],
            ReadOnlyMemory<byte>.Empty,
            [],
            lifetime.Token);

        Activity? inbound = await serverActivity.Task.WaitAsync(lifetime.Token);
        Message request = await receivedRequest.Task.WaitAsync(lifetime.Token);
        Assert.IsNotNull(inbound);
        Assert.AreEqual(ActivityIdFormat.W3C, inbound.IdFormat);
        Assert.AreEqual(ambient.TraceId, inbound.TraceId);
        Assert.AreEqual(ActivityKind.Server, inbound.Kind);
        Activity clientActivity = activities.Single(activity =>
            activity.Kind == ActivityKind.Client && activity.TraceId == ambient.TraceId);
        (ActivityTraceId requestTraceId, ActivitySpanId requestSpanId) = ParseTraceParent(request.TraceParent);
        Assert.AreEqual(ActivityIdFormat.W3C, clientActivity.IdFormat);
        Assert.AreEqual(ambient.TraceId, clientActivity.TraceId);
        Assert.AreEqual(ambient.SpanId, clientActivity.ParentSpanId);
        Assert.AreEqual(clientActivity.TraceId, requestTraceId);
        Assert.AreEqual(clientActivity.SpanId, requestSpanId);
        Assert.AreEqual(clientActivity.SpanId, inbound.ParentSpanId);
        Assert.IsTrue(serverParents.Single(parent => parent.TraceId == ambient.TraceId).IsRemote);
        Assert.AreEqual(request.TraceParent, response.TraceParent);
    }

    [TestMethod]
    [DoNotParallelize]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-002")]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-003")]
    public async Task TracingUsesW3CIdsWhenHierarchicalFormatIsForced()
    {
        ActivityIdFormat previousFormat = Activity.DefaultIdFormat;
        bool previousForceDefault = Activity.ForceDefaultIdFormat;
        Activity? previousActivity = Activity.Current;
        try
        {
            Activity.Current = null;
            Activity.DefaultIdFormat = ActivityIdFormat.Hierarchical;
            Activity.ForceDefaultIdFormat = true;

            var clientActivities = new ConcurrentQueue<Activity>();
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name is "Mauve.Rpc",
                Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
                {
                    if (options.Kind == ActivityKind.Server)
                    {
                        return ActivitySamplingResult.None;
                    }

                    return ActivitySamplingResult.AllDataAndRecorded;
                },
            };
            listener.ActivityStopped = clientActivities.Enqueue;
            ActivitySource.AddActivityListener(listener);

            using var lifetime = Lifetime();
            await using ITransportListener transport = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
            await using ITransportConnection connector = await TcpTransport.ConnectAsync(transport.Endpoint, cancellationToken: lifetime.Token);
            await using ITransportConnection acceptor = await transport.AcceptAsync(lifetime.Token);
            var serverActivity = new TaskCompletionSource<Activity?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var receivedRequest = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var server = new RpcSession(acceptor)
            {
                OnRequestFlowAsync = (flow, token) =>
                {
                    Message request = flow.Request;
                    RpcRespondAsync respond = flow.RespondAsync;
                    serverActivity.SetResult(Activity.Current);
                    receivedRequest.SetResult(request);
                    return respond(200, request.Payloads, [], token);
                }
            };
            await using var client = new RpcSession(connector);

            await client.Request(
                "/hierarchical-default",
                "",
                [],
                ReadOnlyMemory<byte>.Empty,
                [],
                lifetime.Token);

            Message request = await receivedRequest.Task.WaitAsync(lifetime.Token);
            Activity? clientActivity = clientActivities.Single(activity => activity.Kind == ActivityKind.Client);
            Activity? inboundActivity = await serverActivity.Task.WaitAsync(lifetime.Token);
            ActivityContext transmittedContext = ParseTraceParentContext(request.TraceParent);
            Assert.AreEqual(ActivityIdFormat.W3C, clientActivity.IdFormat);
            Assert.AreNotEqual(default, transmittedContext.TraceId);
            Assert.AreEqual(clientActivity.TraceId, transmittedContext.TraceId);
            Assert.AreEqual(clientActivity.SpanId, transmittedContext.SpanId);
            Assert.IsNull(inboundActivity);
        }
        finally
        {
            Activity.Current = previousActivity;
            Activity.DefaultIdFormat = previousFormat;
            Activity.ForceDefaultIdFormat = previousForceDefault;
        }
    }

    [TestMethod]
    [DoNotParallelize]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-002")]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-003")]
    public async Task DeclinedServerSamplingPreservesContextWithoutCreatingActivities()
    {
        var started = new ConcurrentQueue<Activity>();
        int mauveSamples = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
            {
                if (options.Source.Name is "Mauve.Rpc")
                {
                    Interlocked.Increment(ref mauveSamples);
                }

                return ActivitySamplingResult.None;
            },
            ActivityStarted = started.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        string traceParent = CreateTraceParent();
        using var lifetime = Lifetime();
        await using ITransportListener transport = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection connector = await TcpTransport.ConnectAsync(transport.Endpoint, cancellationToken: lifetime.Token);
        await using ITransportConnection acceptor = await transport.AcceptAsync(lifetime.Token);

        var clientRequest = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clientActivity = new TaskCompletionSource<Activity?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var client = new RpcSession(connector)
        {
            OnRequestFlowAsync = (flow, token) =>
            {
                Message request = flow.Request;
                RpcRespondAsync respond = flow.RespondAsync;
                clientActivity.SetResult(Activity.Current);
                clientRequest.SetResult(request);
                return respond(200, request.Payloads, [], token);
            }
        };

        await using var server = new RpcSession(acceptor);
        var serverActivity = new TaskCompletionSource<Activity?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reverseResponse = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.OnRequestFlowAsync = async (flow, token) =>
        {
            Message request = flow.Request;
            RpcRespondAsync respond = flow.RespondAsync;
            serverActivity.SetResult(Activity.Current);
            await Task.Yield();
            Message response = await server.Request(
                "/reverse",
                "",
                [],
                ReadOnlyMemory<byte>.Empty,
                [],
                token);
            reverseResponse.SetResult(response);
            await respond(200, request.Payloads, [], token);
        };

        Message outerResponse = await client.Request(
            "/outer",
            "",
            traceParent,
            [],
            ReadOnlyMemory<byte>.Empty,
            [],
            lifetime.Token);

        Message reverseRequest = await clientRequest.Task.WaitAsync(lifetime.Token);
        Activity? serverCurrent = await serverActivity.Task.WaitAsync(lifetime.Token);
        Activity? clientCurrent = await clientActivity.Task.WaitAsync(lifetime.Token);
        Message reverse = await reverseResponse.Task.WaitAsync(lifetime.Token);
        Assert.IsNull(serverCurrent);
        Assert.IsNull(clientCurrent);
        Assert.AreEqual(traceParent, reverseRequest.TraceParent);
        Assert.AreEqual(traceParent, reverse.TraceParent);
        Assert.AreEqual(traceParent, outerResponse.TraceParent);
        Assert.IsGreaterThan(0, Volatile.Read(ref mauveSamples));
        Assert.IsEmpty(started.Where(activity => activity.OperationName is "RPC request" or "RPC server"));
    }

    [TestMethod]
    [DoNotParallelize]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-002")]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-003")]
    public async Task TypedAutomaticRequestSerializesAndPropagatesTraceContext()
    {
        var activities = new ConcurrentQueue<Activity>();
        using var rpcListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Mauve.Rpc",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        rpcListener.ActivityStopped = activities.Enqueue;
        ActivitySource.AddActivityListener(rpcListener);

        using var ambientSource = new ActivitySource("Mauve.Rpc.Tests.Ambient");
        using var ambientListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Mauve.Rpc.Tests.Ambient",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(ambientListener);
        using Activity? ambient = ambientSource.StartActivity("ambient");
        Assert.IsNotNull(ambient);

        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        await using ITransportConnection acceptor = await listener.AcceptAsync(lifetime.Token);
        var serverActivity = new TaskCompletionSource<Activity?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var receivedRequest = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSession(acceptor)
        {
            OnRequestFlowAsync = (flow, token) =>
            {
                Message request = flow.Request;
                RpcRespondAsync respond = flow.RespondAsync;
                serverActivity.SetResult(Activity.Current);
                receivedRequest.SetResult(request);
                return respond(200, [], [], token);
            }
        };
        var serializer = new CountingSerializer();
        await using var client = new RpcSession(connector, serializer: serializer);

        await client.Request("/typed", "", [], 7, [], lifetime.Token);

        Activity? inbound = await serverActivity.Task.WaitAsync(lifetime.Token);
        Message request = await receivedRequest.Task.WaitAsync(lifetime.Token);
        Assert.AreEqual(1, serializer.Calls);
        Assert.IsNotNull(inbound);
        (ActivityTraceId traceId, ActivitySpanId spanId) = ParseTraceParent(request.TraceParent);
        Assert.AreEqual(ambient.TraceId, traceId);
        Assert.AreEqual(spanId, inbound.ParentSpanId);
        Assert.AreEqual(ambient.TraceId, inbound.TraceId);
        await WaitForAsync(
            () => activities.Any(a => a.Kind == ActivityKind.Client && a.TraceId == ambient.TraceId),
            lifetime.Token);
        Activity clientActivity = activities.Single(a => a.Kind == ActivityKind.Client && a.TraceId == ambient.TraceId);
        Assert.AreEqual(clientActivity.SpanId, spanId);
        Assert.AreEqual(ambient.SpanId, clientActivity.ParentSpanId);
    }

    [TestMethod]
    [DoNotParallelize]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-003")]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-004")]
    public async Task ReverseRequestFromCancellationCallbackKeepsIncomingTraceContext()
    {
        string traceParent = CreateTraceParent();
        using var lifetime = Lifetime();
        await using ITransportListener transport = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection connector = await TcpTransport.ConnectAsync(transport.Endpoint, cancellationToken: lifetime.Token);
        await using ITransportConnection acceptor = await transport.AcceptAsync(lifetime.Token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reverseRequest = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var client = new RpcSession(connector)
        {
            OnRequestFlowAsync = (flow, token) =>
            {
                reverseRequest.SetResult(flow.Request);
                return flow.RespondAsync(200, [], [], token);
            }
        };
        RpcSession? server = null;
        await using (server = new RpcSession(acceptor))
        {
            server.OnRequestFlowAsync = async (flow, token) =>
            {
                started.SetResult();
                await release.Task.WaitAsync(token);
                await flow.RespondAsync(200, [], [], token);
            };
            server.OnCancelAsync = async (_, _, respond, token) =>
            {
                await Task.Yield();
                await server.Request("/reverse", "", [], ReadOnlyMemory<byte>.Empty, [], token);
                await respond(201, [], [], token);
            };

            RpcRequestFlow flow = await client.StartRequestAsync("/long", "", traceParent, [],
                ReadOnlyMemory<byte>.Empty, [], null, cancellationToken: lifetime.Token);
            await started.Task.WaitAsync(lifetime.Token);
            await flow.CancelAsync(default, [], lifetime.Token);

            Message reverse = await reverseRequest.Task.WaitAsync(lifetime.Token);
            Assert.AreEqual(ActivityTraceId.CreateFromString(traceParent.AsSpan(3, 32)),
                ParseTraceParentContext(reverse.TraceParent).TraceId);
            release.SetResult();
            await flow.Response.WaitAsync(lifetime.Token);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-006")]
    public async Task AutomaticTracingDoesNotAddTagsOrChangeHeaders()
    {
        var activities = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Mauve.Rpc",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        listener.ActivityStopped = activities.Enqueue;
        ActivitySource.AddActivityListener(listener);

        using var lifetime = Lifetime();
        await using ITransportListener transport = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection connector = await TcpTransport.ConnectAsync(transport.Endpoint, cancellationToken: lifetime.Token);
        await using ITransportConnection acceptor = await transport.AcceptAsync(lifetime.Token);
        var received = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSession(acceptor)
        {
            OnRequestFlowAsync = (flow, token) =>
            {
                Message request = flow.Request;
                RpcRespondAsync respond = flow.RespondAsync;
                received.SetResult(request);
                return respond(200, [], [new("X-Response", "unchanged")], token);
            }
        };
        await using var client = new RpcSession(connector);

        Message response = await client.Request(
            "/metadata",
            "",
            [new("X-Application", "unchanged")],
            ReadOnlyMemory<byte>.Empty,
            [],
            lifetime.Token);

        Message request = await received.Task.WaitAsync(lifetime.Token);
        Assert.AreEqual("unchanged", request.Headers["X-Application"]);
        Assert.AreEqual("unchanged", response.Headers["X-Response"]);
        await WaitForAsync(
            () => activities.Any(a => a.Kind == ActivityKind.Client) && activities.Any(a => a.Kind == ActivityKind.Server),
            lifetime.Token);
        foreach (Activity activity in activities)
        {
            Assert.IsEmpty(activity.TagObjects);
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(10, cancellationToken);
        }
    }

    private sealed class CountingSerializer : IArgumentSerializer
    {
        internal int Calls { get; private set; }

        public ReadOnlyMemory<byte> Serialize<T>(T value)
        {
            Calls++;
            return new byte[] { 0x07 };
        }
    }

    private static (ActivityTraceId TraceId, ActivitySpanId SpanId) ParseTraceParent(string traceParent)
    {
        ActivityContext.TryParse(traceParent, null, out ActivityContext context);
        return (context.TraceId, context.SpanId);
    }

    private static ActivityContext ParseTraceParentContext(string traceParent)
    {
        ActivityContext.TryParse(traceParent, null, out ActivityContext context);
        return context;
    }

    private static string CreateTraceParent()
    {
        return $"00-{ActivityTraceId.CreateRandom()}-{ActivitySpanId.CreateRandom()}-01";
    }

    private CancellationTokenSource Lifetime()
    {
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        return lifetime;
    }

    public TestContext TestContext { get; set; }
}
