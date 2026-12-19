using System.Buffers;
using System.Diagnostics;
using CborReader = System.Formats.Cbor.CborReader;
using CborReaderState = System.Formats.Cbor.CborReaderState;
using System.Text;
using System.Text.Json;
using Dahomey.Cbor.Attributes;
using Dahomey.Cbor.Serialization;
using Mauve.Rpc.Cli;
using Mauve.Rpc.Protocol;
using Mauve.Rpc.Transport.Tcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Cli.Tests;

public sealed record TestItem(int Id, string Name);
public sealed record TestArguments(List<TestItem> Items);

[CborSerializable(typeof(TestArguments))]
[CborSerializable(typeof(TestItem))]
[CborSerializable(typeof(List<TestItem>))]
internal sealed partial class TestCborContext : CborSerializerContext;

[TestClass]
public sealed class CliTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0006/FEAT-0006-004")]
    public void GeneratedRecordAndCollectionProduceIndependentlyReadableCborAndRejectMissingRoot()
    {
        var serializer = new DahomeyArgumentSerializer(new TestCborContext(), new HashSet<Type> { typeof(TestArguments) });
        var arguments = new TestArguments([new(42, "hello")]);
        ReadOnlyMemory<byte> bytes = serializer.Serialize(arguments);
        var reader = new CborReader(bytes);
        reader.ReadStartMap();
        Assert.AreEqual("Items", reader.ReadTextString());
        reader.ReadStartArray();
        reader.ReadStartMap();
        var values = new Dictionary<string, object>();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            string name = reader.ReadTextString();
            values[name] = name == "Id" ? reader.ReadInt32() : reader.ReadTextString();
        }

        reader.ReadEndMap();
        reader.ReadEndArray();
        reader.ReadEndMap();
        Assert.AreEqual(0, reader.BytesRemaining);
        Assert.AreEqual(42, values["Id"]);
        Assert.AreEqual("hello", values["Name"]);
        Assert.ThrowsExactly<NotSupportedException>(() => serializer.Serialize(new object()));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0006/FEAT-0006-002")]
    public async Task EchoDescribesEveryFieldAndBinaryPayloadWithoutLeakingToRoutineErrors()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        await using var listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using var server = new RpcSessionListener(listener)
        {
            OnError = error => Assert.Fail(error.Message),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = CliHandlers.HandleAsync;
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token)))
        {
            const string traceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";
            Message response = await client.Request("/echo", "secret", traceParent,
                [new("X-Example", "value")], new ReadOnlyMemory<byte>(new byte[] { 0xa0 }),
                [new("binary", "application/octet-stream", new ReadOnlySequence<byte>(new byte[] { 0, 255, 27 }))], lifetime.Token);
            Assert.AreEqual((ushort)200, response.StatusCode);
            using JsonDocument document = JsonDocument.Parse(response.Payloads[1].Content.ToArray());
            JsonElement root = document.RootElement;
            Assert.AreEqual("Request", root.GetProperty("messageType").GetString());
            Assert.AreEqual(response.FlowId, root.GetProperty("flowId").GetUInt32());
            Assert.AreEqual((uint)response.MessageId, root.GetProperty("messageId").GetUInt32());
            Assert.AreEqual(0, root.GetProperty("statusCode").GetInt32());
            Assert.AreEqual("/echo", root.GetProperty("target").GetString());
            Assert.AreEqual("secret", root.GetProperty("authorization").GetString());
            Assert.AreEqual("value", root.GetProperty("headers").GetProperty("X-Example").GetString());
            Assert.AreEqual(traceParent, root.GetProperty("traceParent").GetString());
            JsonElement payload = root.GetProperty("payloads")[1];
            Assert.AreEqual("binary", payload.GetProperty("name").GetString());
            Assert.AreEqual("application/octet-stream", payload.GetProperty("contentType").GetString());
            Assert.AreEqual(3, payload.GetProperty("length").GetInt32());
            Assert.AreSequenceEqual(new byte[] { 0, 255, 27 }, payload.GetProperty("contentBase64").GetBytesFromBase64());
        }

        await lifetime.CancelAsync();
        await run;
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0006/FEAT-0006-002")]
    public async Task EchoAcceptsLargestFittingDescriptionAndRejectsNextPayloadByte()
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(20));
        await using var listener = TcpTransport.Listen(new Uri("tcp://127.0.0.1:0/"));
        await using var server = new RpcSessionListener(listener)
        {
            OnError = error => Assert.Fail(error.Message),
            OnSessionAsync = (session, _) =>
            {
                session.OnRequestFlowAsync = CliHandlers.HandleAsync;
                return Task.CompletedTask;
            }
        };
        Task run = server.RunAsync(lifetime.Token);
        await using (var client = new RpcSession(await TcpTransport.ConnectAsync(listener.Endpoint, cancellationToken: lifetime.Token)))
        {
            async Task<Message> Echo(int length) => await client.Request("/echo", "", "", [], ReadOnlyMemory<byte>.Empty,
                [new("body", "text/plain", new ReadOnlySequence<byte>(new byte[length]))], lifetime.Token);
            Message empty = await Echo(0);
            long overhead = empty.Payloads[1].Content.Length;
            const int limit = 8 * 1024 * 1024;
            int largest = (int)((limit - overhead) / 4 * 3);
            long DescriptionBytes(int length) => overhead + length.ToString(System.Globalization.CultureInfo.InvariantCulture).Length - 1 +
                4L * ((length + 2L) / 3);
            while (DescriptionBytes(largest) > limit)
            {
                largest--;
            }

            Assert.IsLessThanOrEqualTo((long)limit, DescriptionBytes(largest));
            Assert.IsGreaterThan((long)limit, DescriptionBytes(largest + 1));
            Message accepted = await Echo(largest);
            Assert.AreEqual((ushort)200, accepted.StatusCode);
            Assert.AreEqual(DescriptionBytes(largest), accepted.Payloads[1].Content.Length);
            Message rejected = await Echo(largest + 1);
            Assert.AreEqual((ushort)413, rejected.StatusCode);
            Assert.IsEmpty(rejected.Payloads);
        }

        await lifetime.CancelAsync();
        await run;
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0006/FEAT-0006-001")]
    [TestProperty("Requirement", "FEAT-0006/FEAT-0006-003")]
    public async Task RealCliProcessesExchangeMessagesOverBothTransports()
    {
        string root = FindRoot();
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string extension = OperatingSystem.IsWindows() ? ".exe" : "";
        string cli = Path.Combine(root, "src", "Mauve.Rpc.Cli", "bin", configuration, "net11.0", $"Mauve.Rpc.Cli{extension}");
        string smoke = Path.Combine(root, "tests", "Mauve.Rpc.Smoke", "bin", configuration, "net11.0", $"Mauve.Rpc.Smoke{extension}");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(75));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(smoke)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { cli }
            }
        };
        process.Start();
        Task<string> output = process.StandardOutput.ReadToEndAsync(lifetime.Token);
        Task<string> errors = process.StandardError.ReadToEndAsync(lifetime.Token);
        try
        {
            await process.WaitForExitAsync(lifetime.Token);
            Assert.AreEqual(0, process.ExitCode, await errors + await output);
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

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0006/FEAT-0006-003")]
    public async Task CanceledSmokeCleanupKillsServerThatIgnoresTermination()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("This test requires POSIX signal handling.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var server = new Process
        {
            StartInfo = new ProcessStartInfo("/bin/sh")
            {
                RedirectStandardOutput = true,
                ArgumentList = { "-c", "trap '' TERM; echo ready; exec /bin/sleep 120" }
            }
        };
        server.Start();
        try
        {
            Assert.AreEqual("ready", await server.StandardOutput.ReadLineAsync(timeout.Token));
            using var canceled = new CancellationTokenSource();
            await canceled.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                Mauve.Rpc.Smoke.Program.StopServerAsync(server, canceled.Token).WaitAsync(timeout.Token));
            Assert.IsTrue(server.HasExited);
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

    private static string FindRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Mauve.Rpc.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Cannot locate the repository root.");
    }

    public TestContext TestContext { get; set; }
}
