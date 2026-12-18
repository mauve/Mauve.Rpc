using System.Buffers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Protocol.Tests;

[TestClass]
public sealed class MessageWriterTests
{
    private static readonly MessageReaderLimits Limits = new(200_000, 100_000, 255, 100_000);

    private static MessageWriterHeader Header(params PayloadDescriptor[] payloads) =>
        new(MessageType.Request, 0x12345678, 0x9abc, 0x1234,
            "", "x", "", [], payloads);

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-020")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-021")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-022")]
    public async Task WritesIndependentlySpecifiedHeaderAndPreservesFlowAndMessageIdentifiers()
    {
        using var output = new MemoryStream();
        var writer = new MessageWriter(output, Limits);
        await writer.WriteHeaderAsync(Header(), TestContext.CancellationToken);
        writer.Complete();
        byte[] expected =
        [
            1, 0x18, 0, 0, (byte)'r', (byte)'e', (byte)'q',
            0x78, 0x56, 0x34, 0x12, 0xbc, 0x9a, 0x34, 0x12,
            0, 0, 1, 0, (byte)'x', 0, 0, 0, 0
        ];
        Assert.AreSequenceEqual(expected, output.ToArray());
        Message message = new MessageReader(Limits).Read(expected);
        Assert.AreEqual(0x12345678u, message.FlowId);
        Assert.AreEqual((ushort)0x9abc, message.MessageId);
        Assert.AreEqual((ushort)0x1234, message.StatusCode);

        var receiver = new RecordingHeaderReceiver();
        var parser = new HeaderParser(Limits, receiver);
        foreach (byte value in expected)
        {
            parser.Parse(new byte[] { value });
        }

        Assert.AreEqual(0x12345678u, receiver.Header!.FlowId);
        Assert.AreEqual((ushort)0x9abc, receiver.Header.MessageId);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-020")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-021")]
    public async Task WritesAndReadsEveryMessageTypeAtIdentifierBoundaries()
    {
        var messageTypes = new (MessageType Type, string Token)[]
        {
            (MessageType.Request, "req"),
            (MessageType.Response, "res"),
            (MessageType.Notification, "not"),
            (MessageType.Cancel, "can"),
            (MessageType.CancelResponse, "crs")
        };

        foreach (var (type, token) in messageTypes)
        {
            using var output = new MemoryStream();
            var writer = new MessageWriter(output, Limits);
            await writer.WriteHeaderAsync(Header() with
            {
                MessageType = type,
                FlowId = uint.MaxValue,
                MessageId = ushort.MaxValue
            }, TestContext.CancellationToken);
            writer.Complete();

            byte[] frame = output.ToArray();
            Assert.AreEqual(token, System.Text.Encoding.ASCII.GetString(frame, 4, 3));
            Message message = new MessageReader(Limits).Read(frame);
            Assert.AreEqual(type, message.MessageType);
            Assert.AreEqual(uint.MaxValue, message.FlowId);
            Assert.AreEqual(ushort.MaxValue, message.MessageId);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-017")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-001")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-003")]
    public async Task WritesMixedPayloadModesAndReadsAtEverySplit()
    {
        using var output = new MemoryStream();
        var writer = new MessageWriter(output, Limits);
        await writer.WriteHeaderAsync(Header(new("arguments", "cbor"), new("file", "")), TestContext.CancellationToken);
        await writer.BeginSizedPayloadAsync(2, TestContext.CancellationToken);
        await writer.WritePayloadAsync(new byte[] { 10 }, TestContext.CancellationToken);
        await writer.WritePayloadAsync(new byte[] { 11 }, TestContext.CancellationToken);
        await writer.EndPayloadAsync(TestContext.CancellationToken);
        await writer.BeginChunkedPayloadAsync(TestContext.CancellationToken);
        await writer.WritePayloadAsync(new byte[] { 20, 21 }, TestContext.CancellationToken);
        await writer.WritePayloadAsync(ReadOnlyMemory<byte>.Empty, TestContext.CancellationToken);
        await writer.WritePayloadAsync(new byte[] { 22 }, TestContext.CancellationToken);
        await writer.EndPayloadAsync(TestContext.CancellationToken);
        writer.Complete();

        byte[] frame = output.ToArray();
        int headerSize = frame[1] | (frame[2] << 8) | (frame[3] << 16);
        Assert.AreSequenceEqual(new byte[]
        {
            1, 2, 0, 0, 0, 10, 11,
            2, 2, 0, 20, 21, 1, 0, 22, 0, 0
        }, frame[headerSize..]);
        Message message = new MessageReader(Limits).Read(frame);
        Assert.AreSequenceEqual(new byte[] { 10, 11 }, message.Payloads[0].Content.ToArray());
        Assert.AreSequenceEqual(new byte[] { 20, 21, 22 }, message.Payloads[1].Content.ToArray());
        Assert.IsFalse(message.Payloads[1].Content.IsSingleSegment);
        frame[headerSize + 10] = 99;
        Assert.AreSequenceEqual(new byte[] { 99, 21, 22 }, message.Payloads[1].Content.ToArray());

        for (int split = 0; split <= frame.Length; split++)
        {
            var receiver = new RecordingMessageReceiver();
            var parser = new MessageParser(Limits, receiver);
            ParseResult first = parser.Parse(frame.AsMemory(0, split));
            Assert.AreEqual(split, first.BytesConsumed);
            ParseResult second = parser.Parse(frame.AsMemory(split));
            Assert.AreEqual(ParseStatus.Completed, second.Status, $"Split {split}");
            Assert.AreSequenceEqual(new byte[] { 99, 21, 22 }, receiver.Payloads[1]);
        }

        var trailingParser = new MessageParser(Limits, new RecordingMessageReceiver());
        byte[] trailing = [.. frame, 0xee];
        ParseResult withTrailing = trailingParser.Parse(trailing);
        Assert.AreEqual(ParseStatus.Completed, withTrailing.Status);
        Assert.AreEqual(frame.Length, withTrailing.BytesConsumed);
        Assert.ThrowsExactly<FormatException>(() => new MessageReader(Limits).Read(trailing));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-018")]
    public async Task SplitsLargeChunksAndEnforcesContentAndWireLimits()
    {
        byte[] content = new byte[65_536];
        content[^1] = 123;
        using var output = new MemoryStream();
        var writer = new MessageWriter(output, Limits);
        await writer.WriteHeaderAsync(Header(new PayloadDescriptor("arguments", "cbor")), TestContext.CancellationToken);
        await writer.BeginChunkedPayloadAsync(TestContext.CancellationToken);
        await writer.WritePayloadAsync(content, TestContext.CancellationToken);
        await writer.EndPayloadAsync(TestContext.CancellationToken);
        writer.Complete();
        byte[] frame = output.ToArray();
        int headerSize = frame[1] | (frame[2] << 8) | (frame[3] << 16);
        Assert.AreEqual((byte)2, frame[headerSize]);
        Assert.AreEqual((byte)255, frame[headerSize + 1]);
        Assert.AreEqual((byte)255, frame[headerSize + 2]);
        Assert.AreEqual((byte)1, frame[headerSize + 3 + 65_535]);
        Assert.AreEqual((byte)0, frame[headerSize + 4 + 65_535]);
        var reader = new MessageReader(new(frame.Length, headerSize, 1, content.Length));
        Assert.AreSequenceEqual(content, reader.Read(frame).Payloads[0].Content.ToArray());
        Assert.ThrowsExactly<FormatException>(() =>
            new MessageReader(new(frame.Length - 1, headerSize, 1, content.Length)).Read(frame));
        Assert.ThrowsExactly<FormatException>(() =>
            new MessageReader(new(frame.Length, headerSize, 1, content.Length - 1)).Read(frame));

        using var limitedOutput = new MemoryStream();
        var limited = new MessageWriter(limitedOutput, new(headerSize + 5, headerSize, 1, 2));
        await limited.WriteHeaderAsync(Header(new PayloadDescriptor("arguments", "cbor")), TestContext.CancellationToken);
        await limited.BeginChunkedPayloadAsync(TestContext.CancellationToken);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => limited.WritePayloadAsync(new byte[] { 1 }, TestContext.CancellationToken).AsTask());
        await limited.EndPayloadAsync(TestContext.CancellationToken);
        limited.Complete();
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-017")]
    public async Task EnforcesPayloadCompletionAndRejectsInvalidFraming()
    {
        using var output = new MemoryStream();
        var writer = new MessageWriter(output, Limits);
        await writer.WriteHeaderAsync(Header(new PayloadDescriptor("arguments", "cbor")), TestContext.CancellationToken);
        await writer.BeginSizedPayloadAsync(2, TestContext.CancellationToken);
        await writer.WritePayloadAsync(new byte[] { 1 }, TestContext.CancellationToken);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => writer.EndPayloadAsync(TestContext.CancellationToken).AsTask());
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => writer.WritePayloadAsync(new byte[] { 2, 3 }, TestContext.CancellationToken).AsTask());
        Assert.ThrowsExactly<InvalidOperationException>(writer.Complete);
        await writer.WritePayloadAsync(new byte[] { 2 }, TestContext.CancellationToken);
        await writer.EndPayloadAsync(TestContext.CancellationToken);
        writer.Complete();
        Assert.ThrowsExactly<InvalidOperationException>(writer.Complete);

        byte[] frame = output.ToArray();
        int headerSize = frame[1] | (frame[2] << 8) | (frame[3] << 16);
        frame[headerSize] = 3;
        Assert.ThrowsExactly<FormatException>(() => new MessageReader(Limits).Read(frame));
        frame[headerSize] = 2;
        byte[] unterminated = frame[..^1];
        Assert.ThrowsExactly<FormatException>(() => new MessageReader(Limits).Read(unterminated));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    public async Task RejectsInvalidMetadataBeforeWriting()
    {
        MessageWriterHeader valid = Header(new PayloadDescriptor("arguments", "cbor"));
        MessageWriterHeader[] invalid =
        [
            valid with { MessageType = (MessageType)99 },
            valid with { TraceParent = "\u0080" },
            valid with { TraceParent = new string('x', 65_536) },
            valid with { Target = "" },
            valid with { Authorization = "\u0080" },
            valid with { Target = new string('x', 65_536) },
            valid with { Headers = [new("bad name", "x")] },
            valid with { Headers = [new("x", "a"), new("x", "b")] },
            valid with { Payloads = [new("wrong", "cbor")] },
            valid with { Payloads = [new("arguments", "cbor"), new("arguments", "")] }
        ];
        foreach (MessageWriterHeader header in invalid)
        {
            using var output = new MemoryStream();
            var writer = new MessageWriter(output, Limits);
            await Assert.ThrowsAsync<ArgumentException>(() => writer.WriteHeaderAsync(header, TestContext.CancellationToken).AsTask());
            Assert.AreEqual(0L, output.Length);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    public async Task StreamFailureAndCancellationAreTerminal()
    {
        using var output = new FailingStream();
        var writer = new MessageWriter(output, Limits);
        await writer.WriteHeaderAsync(Header(new PayloadDescriptor("arguments", "cbor")), TestContext.CancellationToken);
        await Assert.ThrowsExactlyAsync<IOException>(() => writer.BeginChunkedPayloadAsync(TestContext.CancellationToken).AsTask());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => writer.BeginChunkedPayloadAsync(TestContext.CancellationToken).AsTask());

        using var cancelledOutput = new MemoryStream();
        var cancelledWriter = new MessageWriter(cancelledOutput, Limits);
        using var source = new CancellationTokenSource();
        source.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => cancelledWriter.WriteHeaderAsync(Header(), source.Token).AsTask());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => cancelledWriter.WriteHeaderAsync(Header(), TestContext.CancellationToken).AsTask());
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-020")]
    public async Task WritesEmptyPayloadsAndMaximumIdentifiers()
    {
        using var output = new MemoryStream();
        var writer = new MessageWriter(output, Limits);
        await writer.WriteHeaderAsync(Header(new("arguments", "cbor"), new("other", "")) with
        {
            MessageType = MessageType.Response,
            FlowId = uint.MaxValue,
            MessageId = ushort.MaxValue
        }, TestContext.CancellationToken);
        await writer.BeginChunkedPayloadAsync(TestContext.CancellationToken);
        await writer.WritePayloadAsync(ReadOnlyMemory<byte>.Empty, TestContext.CancellationToken);
        await writer.EndPayloadAsync(TestContext.CancellationToken);
        await writer.BeginSizedPayloadAsync(0, TestContext.CancellationToken);
        await writer.EndPayloadAsync(TestContext.CancellationToken);
        writer.Complete();
        byte[] frame = output.ToArray();
        int headerSize = frame[1] | (frame[2] << 8) | (frame[3] << 16);
        Assert.AreSequenceEqual(new byte[] { 2, 0, 0, 1, 0, 0, 0, 0 }, frame[headerSize..]);
        Message message = new MessageReader(Limits).Read(frame);
        Assert.AreEqual(uint.MaxValue, message.FlowId);
        Assert.AreEqual(ushort.MaxValue, message.MessageId);
        Assert.AreEqual(0L, message.Payloads[0].Content.Length);
        Assert.AreEqual(0L, message.Payloads[1].Content.Length);
        Assert.IsTrue(output.CanWrite);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-022")]
    public async Task WritesValidFieldsAndEnforcesHeaderBounds()
    {
        const string trace = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";
        using var output = new MemoryStream();
        var writer = new MessageWriter(output, Limits);
        await writer.WriteHeaderAsync(Header() with
        {
            TraceParent = trace,
            Target = new string('x', ushort.MaxValue),
            Authorization = "secret",
            Headers = [new("Name", "first"), new("name", "last")]
        }, TestContext.CancellationToken);
        writer.Complete();
        Message message = new MessageReader(Limits).Read(output.ToArray());
        Assert.AreEqual(ushort.MaxValue, message.Target.Length);
        Assert.AreEqual("secret", message.Authorization);
        Assert.AreEqual("last", message.Headers["NAME"]);
        Assert.AreEqual(trace, message.TraceParent);

        using var invalidOutput = new MemoryStream();
        var invalid = new MessageWriter(invalidOutput, Limits);
        var headers = Enumerable.Range(0, 256).Select(index => new KeyValuePair<string, string>($"x{index}", "")).ToArray();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            invalid.WriteHeaderAsync(Header() with { Headers = headers }, TestContext.CancellationToken).AsTask());
        Assert.AreEqual(0L, invalidOutput.Length);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-022")]
    public async Task RoundTripsVariableLengthTraceparentWithoutInterpretingItsValue()
    {
        string[] values =
        [
            "",
            "not-w3c",
            "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01-extra"
        ];
        foreach (string value in values)
        {
            using var output = new MemoryStream();
            var writer = new MessageWriter(output, Limits);
            await writer.WriteHeaderAsync(Header() with { TraceParent = value }, TestContext.CancellationToken);
            writer.Complete();
            byte[] frame = output.ToArray();
            Assert.AreEqual((byte)value.Length, frame[15]);
            Assert.AreEqual((byte)(value.Length >> 8), frame[16]);
            Assert.AreSequenceEqual(System.Text.Encoding.ASCII.GetBytes(value), frame.AsSpan(17, value.Length).ToArray());
            Assert.AreEqual(value, new MessageReader(Limits).Read(frame).TraceParent);
            Assert.AreEqual(value, new HeaderReader(Limits).Read(frame).TraceParent);
        }

        string longTrace = new('a', 300);
        byte[] expected = Wire.Frame(trace: longTrace);
        using var limitedOutput = new MemoryStream();
        var limitedWriter = new MessageWriter(limitedOutput, new(expected.Length, expected.Length - 1, 0, 0));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            limitedWriter.WriteHeaderAsync(Header() with { TraceParent = longTrace }, TestContext.CancellationToken).AsTask());
        Assert.AreEqual(0L, limitedOutput.Length);
        Assert.ThrowsExactly<FormatException>(() =>
            new MessageReader(new(expected.Length, expected.Length - 1, 0, 0)).Read(expected));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    public async Task EnforcesConfiguredWriterLimitsBeforeWritingExcess()
    {
        MessageWriterHeader header = Header(new PayloadDescriptor("arguments", "cbor"));
        using var tooSmall = new MemoryStream();
        var headerLimited = new MessageWriter(tooSmall, new(1_000, 10, 1, 10));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => headerLimited.WriteHeaderAsync(header, TestContext.CancellationToken).AsTask());
        Assert.AreEqual(0L, tooSmall.Length);
        var countLimited = new MessageWriter(tooSmall, new(1_000, 1_000, 0, 10));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => countLimited.WriteHeaderAsync(header, TestContext.CancellationToken).AsTask());
        Assert.AreEqual(0L, tooSmall.Length);

        using var output = new MemoryStream();
        var payloadLimited = new MessageWriter(output, new(1_000, 1_000, 1, 2));
        await payloadLimited.WriteHeaderAsync(header, TestContext.CancellationToken);
        long length = output.Length;
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => payloadLimited.BeginSizedPayloadAsync(3, TestContext.CancellationToken).AsTask());
        Assert.AreEqual(length, output.Length);
        await payloadLimited.BeginChunkedPayloadAsync(TestContext.CancellationToken);
        await payloadLimited.WritePayloadAsync(new byte[] { 1, 2 }, TestContext.CancellationToken);
        length = output.Length;
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => payloadLimited.WritePayloadAsync(new byte[] { 3 }, TestContext.CancellationToken).AsTask());
        Assert.AreEqual(length, output.Length);
        await payloadLimited.EndPayloadAsync(TestContext.CancellationToken);
        payloadLimited.Complete();
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-019")]
    public async Task RejectsHeaderLargerThanUint24BeforeWriting()
    {
        string value = new('x', ushort.MaxValue);
        var headers = Enumerable.Range(0, byte.MaxValue)
            .Select(index => new KeyValuePair<string, string>($"x{index}", value)).ToArray();
        using var output = new MemoryStream();
        var writer = new MessageWriter(output, new(int.MaxValue, int.MaxValue, 0, 0));
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => writer.WriteHeaderAsync(Header() with { Target = value, Headers = headers }, TestContext.CancellationToken).AsTask());
        Assert.AreEqual(0L, output.Length);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-017")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-018")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-001")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-002")]
    public void ChunkedParserEnforcesLimitsAndRejectsAllTruncations()
    {
        byte[] frame = Wire.Frame([("arguments", "cbor", [1, 2, 3])], chunked: true);
        for (int length = 0; length < frame.Length; length++)
        {
            Assert.ThrowsExactly<FormatException>(() => new MessageReader(Limits).Read(frame.AsMemory(0, length)));
        }

        var receiver = new RecordingMessageReceiver();
        var parser = new MessageParser(Limits, receiver);
        for (int i = 0; i < frame.Length; i++)
        {
            ParseResult result = parser.Parse(frame.AsMemory(i, 1));
            Assert.AreEqual(1, result.BytesConsumed);
            Assert.AreEqual(i == frame.Length - 1 ? ParseStatus.Completed : ParseStatus.NeedMoreData, result.Status);
        }

        Assert.AreSequenceEqual(new byte[] { 1, 2, 3 }, receiver.Payloads[0]);
        Assert.AreEqual(ParseError.PayloadTooLarge,
            new MessageParser(new(frame.Length, frame.Length, 1, 2), new RecordingMessageReceiver()).Parse(frame).Error);
        Assert.AreEqual(ParseError.MessageTooLarge,
            new MessageParser(new(frame.Length - 1, frame.Length, 1, 3), new RecordingMessageReceiver()).Parse(frame).Error);
    }

    private sealed class FailingStream : MemoryStream
    {
        private int writes;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (writes++ > 0)
            {
                throw new IOException("Simulated stream failure.");
            }

            return base.WriteAsync(buffer, cancellationToken);
        }
    }

    public TestContext TestContext { get; set; }
}
