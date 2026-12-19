using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Mauve.Rpc;
using Mauve.Rpc.Cli;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport;
using Mauve.Rpc.Transport.Tcp;
using Mauve.Rpc.Transport.Unix;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Mauve.Rpc.Cli.Tests")]

namespace Mauve.Rpc.Smoke;

internal static class Program
{
    private static ITransportFactory Provider(Uri endpoint) => endpoint.Scheme == "tcp" ?
        new TcpTransportFactory() : new UnixTransportFactory();
    private static async Task<int> Main(string[] args)
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await GeneratedBindingSmoke.VerifyAsync(lifetime.Token);
        if (args is ["--bindings-only"])
        {
            Console.WriteLine("Passed: generated binding smoke.");
            return 0;
        }

        await VerifyTypedRequestAsync("tcp://127.0.0.1:0/", lifetime.Token);
        await VerifyLongRunningAsync(lifetime.Token);
        await VerifyReconnectAsync(lifetime.Token);
        await VerifyInitializerDisposalAsync(lifetime.Token);
        if (args.Length != 1)
        {
            throw new ArgumentException("Supply the CLI executable path for process verification.");
        }

        await VerifyTracingAsync("tcp://127.0.0.1:0/", lifetime.Token);
        await VerifyCliAsync(args[0], "tcp://127.0.0.1:0/", lifetime.Token);
        if (!Socket.OSSupportsUnixDomainSockets)
        {
            throw new PlatformNotSupportedException("The complete smoke run requires Unix-domain sockets.");
        }

        string path = Path.Combine(Path.GetTempPath(), $"rpc-smoke-{Guid.NewGuid():N}.sock");
        try
        {
            await VerifyTypedRequestAsync($"unix://{path}", lifetime.Token);
            File.Delete(path);
            await VerifyCliAsync(args[0], $"unix://{path}", lifetime.Token);
        }
        finally
        {
            File.Delete(path);
        }

        Console.WriteLine("Passed: bidirectional typed requests, automatic tracing with sampled parentage, long-running flow, and real CLI exchanges.");
        return 0;
    }

    private static async Task VerifyInitializerDisposalAsync(CancellationToken cancellationToken)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = new ConcurrentQueue<Exception>();
        var factory = new RpcSessionFactory(new TcpTransportFactory())
        {
            OnError = errors.Enqueue,
            OnConnectedAsync = async (session, _) =>
            {
                await session.DisposeAsync().AsTask().WaitAsync(cancellationToken);
                closed.SetResult();
            }
        };
        await using var listener = factory.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using var connection = await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: cancellationToken);
        await closed.Task.WaitAsync(cancellationToken);
        await listener.DisposeAsync();
        if (!errors.IsEmpty) { throw new AggregateException("Initializer disposal smoke failed.", errors); }
    }

    private static async Task VerifyLongRunningAsync(CancellationToken cancellationToken)
    {
        await using ITransportListener listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSessionListener(listener)
        {
            OnError = error => throw new InvalidOperationException("Long-running smoke session failed.", error),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = async (flow, token) =>
                {
                    await flow.NotifyAsync(0, [], [], token);
                    await accepted.Task.WaitAsync(token);
                    await flow.NotifyAsync(0, [], [], token);
                    await flow.RespondAsync(200, [], [], token);
                };
                session.OnCancelAsync = async (_, _, respond, token) =>
                {
                    await respond(201, [], [], token);
                    accepted.SetResult();
                };
                return Task.CompletedTask;
            }
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task run = server.RunAsync(stop.Token);
        await using (var client = await new RpcSessionFactory(new TcpTransportFactory()).ConnectAsync(listener.Endpoint, cancellationToken))
        {
            int notifications = 0;
            RpcRequestFlow flow = await client.StartRequestAsync("/long", "", "", [], default, [],
                (_, _) => { Interlocked.Increment(ref notifications); return Task.CompletedTask; },
                cancellationToken: cancellationToken);
            RpcCancelResult cancel = await flow.CancelAsync(default, [], cancellationToken);
            Require(cancel.Response?.StatusCode == 201, "Cancellation was not accepted.");
            Message response = await flow.Response.WaitAsync(cancellationToken);
            Require(response.StatusCode == 200 && notifications == 2, "Long-running response or notifications failed.");
        }

        await stop.CancelAsync();
        await run;
    }

    private static async Task VerifyReconnectAsync(CancellationToken cancellationToken)
    {
        var peers = Channel.CreateUnbounded<RpcSession>();
        var listenerFactory = new RpcSessionFactory(new TcpTransportFactory())
        {
            OnError = error => throw new InvalidOperationException("Reconnect smoke failed.", error),
            OnConnectedAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = (flow, token) => flow.RespondAsync(200, [], [], token);
                peers.Writer.TryWrite(session);
                return Task.CompletedTask;
            }
        };
        await using var listener = listenerFactory.Listen(new Uri("tcp://127.0.0.1:0/"));
        var connecting = new RpcSessionFactory(new TcpTransportFactory())
        {
            Reconnect = new RpcReconnectOptions { InitialDelay = TimeSpan.FromMilliseconds(5), MaxDelay = TimeSpan.FromMilliseconds(10) }
        };
        await using var session = await connecting.ConnectAsync(listener.Endpoint, cancellationToken);
        RpcSession first = await peers.Reader.ReadAsync(cancellationToken);
        await first.DisposeAsync();
        await peers.Reader.ReadAsync(cancellationToken);
        while (session.State != RpcSessionState.Ready)
        {
            await Task.Delay(1, cancellationToken);
        }
        Message response = await session.Request("/reconnected", "", "", [], default, [], cancellationToken);
        Require(response.StatusCode == 200 && !session.Completion.IsCompleted, "Reconnect did not recover the same session.");
    }

    private static async Task VerifyTypedRequestAsync(string endpoint, CancellationToken cancellationToken)
    {
        var serializer = new SmokeSerializer();
        var arguments = new SmokeArguments();
        ReadOnlyMemory<byte> bytes = new byte[] { 0xa0 };
        await using ITransportListener listener = Provider(new Uri(endpoint)).Listen(new Uri(endpoint), 16 * 1024 * 1024);
        await using var server = new RpcSessionListener(listener)
        {
            OnError = error => throw new InvalidOperationException("Typed smoke session failed.", error),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = async (flow, token) =>
                {
                    Message request = flow.Request;
                    Message reverse = await session.Request("/reverse", "", "", [],
                        new ReadOnlyMemory<byte>(request.Payloads[0].Content.ToArray()), [], token);
                    Require(reverse.FlowId == request.FlowId, "Independent flow ID spaces did not overlap.");
                    await flow.RespondAsync(200, reverse.Payloads, [], token);
                };
                return Task.CompletedTask;
            }
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task run = server.RunAsync(stop.Token);
        var factory = new RpcSessionFactory(new TcpTransportFactory(), new UnixTransportFactory())
        {
            Serializer = serializer,
            ConfigureSession = session => session.OnRequestFlowAsync =
                (flow, token) => flow.RespondAsync(200, flow.Request.Payloads, [], token)
        };
        await using (var client = await factory.ConnectAsync(listener.Endpoint, cancellationToken))
        {
            Message response = await client.Request("/typed", "", "", [], arguments, [], cancellationToken);
            Require(response.Payloads[0].Content.ToArray().AsSpan().SequenceEqual(bytes.Span), "Typed request bytes changed.");
        }

        await stop.CancelAsync();
        await run;
    }

    private static async Task VerifyTracingAsync(string endpoint, CancellationToken cancellationToken)
    {
        var clientStopped = new TaskCompletionSource<Activity>(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverStopped = new TaskCompletionSource<Activity>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sampledServerParent = new TaskCompletionSource<ActivityContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Mauve.Rpc",
            Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
            {
                if (options.Kind == ActivityKind.Server)
                {
                    sampledServerParent.TrySetResult(options.Parent);
                }

                return ActivitySamplingResult.AllDataAndRecorded;
            },
            ActivityStopped = activity =>
            {
                if (activity.Kind == ActivityKind.Client)
                {
                    clientStopped.TrySetResult(activity);
                }
                else if (activity.Kind == ActivityKind.Server)
                {
                    serverStopped.TrySetResult(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(activityListener);

        using Activity ambient = new Activity("native-smoke-parent")
            .SetIdFormat(ActivityIdFormat.W3C)
            .Start();
        await using ITransportListener listener = Provider(new Uri(endpoint)).Listen(new Uri(endpoint), 16 * 1024 * 1024);
        await using ITransportConnection connector = await Provider(listener.Endpoint).ConnectAsync(listener.Endpoint, 16 * 1024 * 1024, cancellationToken);
        await using ITransportConnection acceptor = await listener.AcceptAsync(cancellationToken);

        var inbound = new TaskCompletionSource<Activity?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new RpcSession(acceptor)
        {
            OnRequestFlowAsync = (flow, token) =>
            {
                Message request = flow.Request;
                RpcRespondAsync respond = flow.RespondAsync;
                inbound.SetResult(Activity.Current);
                received.SetResult(request);
                return respond(200, request.Payloads, [], token);
            }
        };
        await using var client = new RpcSession(connector);

        Message response = await client.Request(
            "/native-trace",
            "",
            [],
            ReadOnlyMemory<byte>.Empty,
            [],
            cancellationToken);

        Message request = await received.Task.WaitAsync(cancellationToken);
        Activity? serverCurrent = await inbound.Task.WaitAsync(cancellationToken);
        Activity clientActivity = await clientStopped.Task.WaitAsync(cancellationToken);
        Activity serverActivity = await serverStopped.Task.WaitAsync(cancellationToken);
        ActivityContext remoteParent = await sampledServerParent.Task.WaitAsync(cancellationToken);
        Require(ActivityContext.TryParse(request.TraceParent, null, out ActivityContext transmitted),
            "Automatic request did not contain a W3C traceparent.");
        Require(clientActivity.IdFormat == ActivityIdFormat.W3C &&
            clientActivity.TraceId == ambient.TraceId &&
            clientActivity.ParentSpanId == ambient.SpanId,
            "Native client Activity was not a W3C child of the ambient Activity.");
        Require(transmitted.TraceId == clientActivity.TraceId &&
            transmitted.SpanId == clientActivity.SpanId &&
            transmitted.TraceFlags == ActivityTraceFlags.Recorded,
            "Automatic request did not transmit its sampled client Activity context.");
        Require(serverCurrent is { IdFormat: ActivityIdFormat.W3C, Kind: ActivityKind.Server } &&
            serverActivity.ParentSpanId == clientActivity.SpanId &&
            serverActivity.TraceId == clientActivity.TraceId,
            "Native server Activity was not parented to the transmitted client span.");
        Require(remoteParent.IsRemote &&
            remoteParent.TraceId == clientActivity.TraceId &&
            remoteParent.SpanId == clientActivity.SpanId,
            "Native server Activity was not sampled with the remote client parent.");
        Require(response.TraceParent == request.TraceParent, "Response did not echo the automatic traceparent.");
    }

    private static async Task VerifyCliAsync(string executable, string endpoint, CancellationToken cancellationToken)
    {
        using Process server = Start(executable, "server", endpoint);
        Task<string> errors = server.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            string? ready = await server.StandardOutput.ReadLineAsync(cancellationToken);
            Require(ready is not null && ready.StartsWith("Listening ", StringComparison.Ordinal), "Server did not report readiness.");
            string bound = ready!["Listening ".Length..];
            var hello = await RunAsync(executable, cancellationToken, "client", bound, "/hello");
            Require(hello.ExitCode == 0 && hello.Output.Contains("Status: 200", StringComparison.Ordinal) &&
                hello.Output.Contains("body (text/plain): hello", StringComparison.Ordinal), "CLI hello failed.");
            var error = await RunAsync(executable, cancellationToken, "client", bound, "/error");
            Require(error.ExitCode != 0 && error.Output.Contains("Status: 500", StringComparison.Ordinal), "CLI error failed.");
            var unknown = await RunAsync(executable, cancellationToken, "client", bound, "/missing");
            Require(unknown.ExitCode != 0 && unknown.Output.Contains("Status: 404", StringComparison.Ordinal), "CLI 404 failed.");
            foreach (string? payload in new string?[] { null, "", "hello \u00e9\n\u001b[31m" })
            {
                string[] command = payload is null ? ["client", bound, "/echo"] : ["client", bound, "/echo", payload];
                var echo = await RunAsync(executable, cancellationToken, command);
                Require(echo.ExitCode == 0 && !echo.Output.Contains('\u001b'), "CLI echo failed or emitted a terminal escape.");
                string line = echo.Output.Split('\n').Single(value => value.StartsWith("body (text/plain): ", StringComparison.Ordinal));
                string description = JsonSerializer.Deserialize(line["body (text/plain): ".Length..].Insert(0, "\"") + "\"",
                    SmokeJsonContext.Default.String)!;
                using JsonDocument document = JsonDocument.Parse(description);
                JsonElement payloads = document.RootElement.GetProperty("payloads");
                Require(payloads.GetArrayLength() == (payload is null ? 1 : 2), "CLI payload presence mismatch.");
                if (payload is not null)
                {
                    Require(Encoding.UTF8.GetString(payloads[1].GetProperty("contentBase64").GetBytesFromBase64()) == payload,
                        "CLI text payload bytes changed.");
                }
            }

            var invalid = await RunAsync(executable, cancellationToken, "client", "tcp://localhost:42/", "/hello");
            Require(invalid.ExitCode != 0 && invalid.Error.Contains("RPC1006", StringComparison.Ordinal), "Invalid endpoint was not reported.");
        }
        finally
        {
            await StopServerAsync(server, cancellationToken);
            string diagnostics = await errors;
            Require(!diagnostics.Contains("RPC1005", StringComparison.Ordinal), "Server reported a session failure during normal exchanges.");
        }
    }

    internal static async Task StopServerAsync(Process server, CancellationToken cancellationToken)
    {
        try
        {
            if (!server.HasExited)
            {
                if (OperatingSystem.IsWindows())
                {
                    server.Kill(entireProcessTree: true);
                }
                else
                {
                    using Process signal = Process.Start(new ProcessStartInfo("/bin/kill")
                    {
                        ArgumentList = { "-TERM", server.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) }
                    }) ?? throw new InvalidOperationException("Could not signal the CLI server.");
                    await signal.WaitForExitAsync(CancellationToken.None);
                }
            }

            await server.WaitForExitAsync(cancellationToken);
            if (!OperatingSystem.IsWindows())
            {
                Require(server.ExitCode == 130, "Server did not shut down through cancellation.");
            }
        }
        finally
        {
            if (!server.HasExited)
            {
                server.Kill(entireProcessTree: true);
                await server.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static Process Start(string executable, params string[] args)
    {
        var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        return Process.Start(start) ?? throw new InvalidOperationException("Could not start the CLI executable.");
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(string executable, CancellationToken cancellationToken,
        params string[] args)
    {
        using Process process = Start(executable, args);
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> errors = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await output, await errors);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed record SmokeArguments;

    // A fixed CBOR fixture tests the injection boundary, not a substitute object serializer.
    private sealed class SmokeSerializer : IArgumentSerializer
    {
        public ReadOnlyMemory<byte> Serialize<T>(T value) => value is SmokeArguments ?
            new byte[] { 0xa0 } : throw new NotSupportedException("Unsupported smoke fixture.");
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class SmokeJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
