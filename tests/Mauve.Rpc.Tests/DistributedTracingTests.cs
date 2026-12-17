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
            OnRequestAsync = (request, respond, token) =>
            {
                received.SetResult(request);
                return respond(200, request.Payloads, [], token);
            }
        };
        await using var client = new RpcClient(connector);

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
            OnRequestAsync = (request, respond, token) =>
            {
                received.SetResult(request);
                return respond(200, [], [], token);
            }
        };
        await using var client = new RpcClient(connector);

        Message response = await client.Request(
            "/explicit", "", invalid, [],
            ReadOnlyMemory<byte>.Empty, [], lifetime.Token);

        Message request = await received.Task.WaitAsync(lifetime.Token);
        Assert.AreEqual(invalid, request.TraceParent);
        Assert.AreEqual(invalid, response.TraceParent);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-002")]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-003")]
    [TestProperty("Requirement", "FEAT-0007/FEAT-0007-004")]
    public async Task AutomaticRequestLinksClientAndServerActivities()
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
        Assert.AreEqual(ActivityIdFormat.W3C, ambient.IdFormat);

        using var lifetime = Lifetime();
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using ITransportConnection connector = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token);
        await using ITransportConnection acceptor = await listener.AcceptAsync(lifetime.Token);
        var serverActivity = new TaskCompletionSource<Activity?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSession(acceptor)
        {
            OnRequestAsync = (request, respond, token) =>
            {
                serverActivity.SetResult(Activity.Current);
                return respond(200, request.Payloads, [], token);
            }
        };
        await using var client = new RpcClient(connector);

        Message response = await client.Request(
            "/automatic",
            "",
            [],
            ReadOnlyMemory<byte>.Empty,
            [],
            lifetime.Token);

        Activity? inbound = await serverActivity.Task.WaitAsync(lifetime.Token);
        Assert.IsNotNull(inbound);
        Assert.AreEqual(ambient.TraceId, inbound.TraceId);
        Assert.AreEqual(ActivityKind.Server, inbound.Kind);
        Assert.AreEqual(ActivityKind.Client, activities.First(activity => activity.Kind == ActivityKind.Client).Kind);
        Assert.AreEqual(ambient.TraceId, response.TraceParent is null ? default : ParseTraceParent(response.TraceParent).TraceId);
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
            OnRequestAsync = (request, respond, token) =>
            {
                received.SetResult(request);
                return respond(200, [], [new("X-Response", "unchanged")], token);
            }
        };
        await using var client = new RpcClient(connector);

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
        foreach (Activity activity in activities)
        {
            Assert.IsEmpty(activity.Tags);
        }
    }

    private static (ActivityTraceId TraceId, ActivitySpanId SpanId) ParseTraceParent(string traceParent)
    {
        ActivityContext.TryParse(traceParent, null, out ActivityContext context);
        return (context.TraceId, context.SpanId);
    }

    private CancellationTokenSource Lifetime()
    {
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        return lifetime;
    }

    public TestContext TestContext { get; set; }
}
