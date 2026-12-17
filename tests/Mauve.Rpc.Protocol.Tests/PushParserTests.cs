using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Protocol.Tests;

[TestClass]
public sealed class PushParserTests
{
    private static readonly MessageReaderLimits Limits = new(16_384, 8_192, 16, 8_192);

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-001")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-003")]
    public void ParsesMessageAtEverySplitAndLeavesFollowingBytesUnconsumed()
    {
        byte[] frame = Wire.Frame([("arguments", "cbor", []), ("file", "", [1, 2, 3])],
            headers: [("Name", "value")]);
        byte[] input = [.. frame, 0xee, 0xff];
        for (int split = 0; split <= frame.Length; split++)
        {
            var receiver = new RecordingMessageReceiver();
            var parser = new MessageParser(Limits, receiver);
            Assert.AreEqual(ParseStatus.NeedMoreData, parser.Parse(ReadOnlyMemory<byte>.Empty).Status);
            ParseResult first = parser.Parse(input.AsMemory(0, split));
            Assert.AreEqual(split, first.BytesConsumed, $"Split {split}");
            ParseResult second = parser.Parse(input.AsMemory(split));
            Assert.AreEqual(ParseStatus.Completed, second.Status, $"Split {split}");
            Assert.AreEqual(frame.Length - split, second.BytesConsumed, $"Split {split}");
            Assert.AreEqual(ParseError.None, second.Error);
            Assert.AreSequenceEqual(new[] { "header", "start:arguments", "end", "start:file", "end" }, receiver.Events);
            Assert.AreEqual("value", receiver.Header!.Headers["name"]);
            Assert.IsEmpty(receiver.Payloads[0]);
            Assert.AreSequenceEqual(new byte[] { 1, 2, 3 }, receiver.Payloads[1]);
            Assert.AreEqual(new ParseResult(ParseStatus.Completed, 0, ParseError.None), parser.Finish());
            Assert.AreEqual(new ParseResult(ParseStatus.Completed, 0, ParseError.None), parser.Parse(input));
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-001")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-003")]
    public void ParsesReusedSingleByteChunksAndBorrowsPayloadMemory()
    {
        byte[] trace = Enumerable.Range(0, 26).Select(i => (byte)i).ToArray();
        byte[] frame = Wire.Frame([("arguments", "cbor", [9, 8, 7])], trace: trace);
        byte[] reusable = new byte[1];
        int chunks = 0;
        var receiver = new RecordingMessageReceiver
        {
            ChunkAction = chunk =>
            {
                Assert.IsTrue(MemoryMarshal.TryGetArray(chunk, out ArraySegment<byte> segment));
                Assert.AreSame(reusable, segment.Array);
                chunks++;
            }
        };
        var parser = new MessageParser(Limits, receiver);
        for (int i = 0; i < frame.Length; i++)
        {
            reusable[0] = frame[i];
            ParseResult result = parser.Parse(reusable);
            Assert.AreEqual(1, result.BytesConsumed);
            Assert.AreEqual(i == frame.Length - 1 ? ParseStatus.Completed : ParseStatus.NeedMoreData, result.Status);
            reusable[0] = 0xff;
        }

        Assert.AreEqual(3, chunks);
        Assert.AreSequenceEqual(new byte[] { 9, 8, 7 }, receiver.Payloads[0]);
        Assert.AreSequenceEqual(trace, receiver.Header!.TraceParent.ToArray());
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-001")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-002")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-003")]
    public void FrameParserUsesCallerLengthAndReportsEarlyEnd()
    {
        byte[] firstChunk = [1, 2];
        var receiver = new RecordingFrameReceiver();
        var parser = new FrameParser(4, 4, receiver);
        Assert.AreEqual(new ParseResult(ParseStatus.NeedMoreData, 2, ParseError.None), parser.Parse(firstChunk));
        Assert.AreEqual(new ParseResult(ParseStatus.NeedMoreData, 0, ParseError.None), parser.Parse(ReadOnlyMemory<byte>.Empty));
        Assert.AreEqual(new ParseResult(ParseStatus.Completed, 2, ParseError.None), parser.Parse(new byte[] { 3, 4, 5 }));
        Assert.AreSequenceEqual(new byte[] { 1, 2, 3, 4 }, receiver.Bytes);
        Assert.AreEqual(new ParseResult(ParseStatus.Completed, 0, ParseError.None), parser.Parse(new byte[] { 6 }));

        var truncated = new FrameParser(2, 2, new RecordingFrameReceiver());
        Assert.AreEqual(ParseStatus.NeedMoreData, truncated.Parse(new byte[] { 1 }).Status);
        Assert.AreEqual(new ParseResult(ParseStatus.Error, 0, ParseError.UnexpectedEnd), truncated.Finish());
        Assert.AreEqual(new ParseResult(ParseStatus.Error, 0, ParseError.UnexpectedEnd), truncated.Parse(new byte[] { 2 }));
        Assert.AreEqual(ParseStatus.Completed, new FrameParser(0, 0, new RecordingFrameReceiver()).Finish().Status);
        Assert.AreEqual(ParseError.FrameTooLarge, new FrameParser(2, 1, new RecordingFrameReceiver()).Parse(ReadOnlyMemory<byte>.Empty).Error);
        Assert.AreEqual(ParseError.InvalidConfiguration, new FrameParser(-1, 1, new RecordingFrameReceiver()).Parse(ReadOnlyMemory<byte>.Empty).Error);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-001")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-003")]
    public void FrameParserBorrowsChunksAtEverySplit()
    {
        byte[] input = [1, 2, 3, 4, 5];
        for (int split = 0; split <= 4; split++)
        {
            var receiver = new RecordingFrameReceiver
            {
                ChunkAction = chunk =>
                {
                    Assert.IsTrue(MemoryMarshal.TryGetArray(chunk, out ArraySegment<byte> segment));
                    Assert.AreSame(input, segment.Array);
                }
            };
            var parser = new FrameParser(4, 4, receiver);
            ParseResult first = parser.Parse(input.AsMemory(0, split));
            Assert.AreEqual(split, first.BytesConsumed);
            ParseResult second = parser.Parse(input.AsMemory(split));
            Assert.AreEqual(ParseStatus.Completed, second.Status);
            Assert.AreEqual(4 - split, second.BytesConsumed);
            Assert.AreSequenceEqual(new byte[] { 1, 2, 3, 4 }, receiver.Bytes);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-001")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-003")]
    public void ComposesFrameAndMessageParsersWithoutLosingTrailingData()
    {
        byte[] frame = Wire.Frame([("arguments", "cbor", [1, 2])]);
        byte[] stream = [.. frame, 0xee];
        var messages = new RecordingMessageReceiver();
        var messagesInFrame = new MessageFrameReceiver(new MessageParser(Limits, messages));
        var frameParser = new FrameParser(frame.Length, frame.Length + 1, messagesInFrame);
        int split = frame.Length / 2;
        Assert.AreEqual(ParseStatus.NeedMoreData, frameParser.Parse(stream.AsMemory(0, split)).Status);
        ParseResult result = frameParser.Parse(stream.AsMemory(split));
        Assert.AreEqual(ParseStatus.Completed, result.Status);
        Assert.AreEqual(frame.Length - split, result.BytesConsumed);
        Assert.AreEqual(ParseStatus.Completed, messagesInFrame.Result.Status);
        Assert.IsFalse(messagesInFrame.HasTrailingBytes);
        Assert.AreSequenceEqual(new byte[] { 1, 2 }, messages.Payloads[0]);

        var tooLong = new MessageFrameReceiver(new MessageParser(Limits, new RecordingMessageReceiver()));
        var longFrame = new FrameParser(frame.Length + 1, frame.Length + 1, tooLong);
        Assert.AreEqual(ParseStatus.NeedMoreData, longFrame.Parse(frame).Status);
        Assert.AreEqual(ParseStatus.Completed, longFrame.Parse(stream.AsMemory(frame.Length)).Status);
        Assert.IsTrue(tooLong.HasTrailingBytes);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-001")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-003")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-004")]
    public void HeaderParserHandlesAllSplitsAndHeaderReaderRequiresExactInput()
    {
        byte[] frame = Wire.Frame([("arguments", "cbor", [1])],
            type: "crs", flowId: 0x12345678, messageId: 0xabcd, authorization: "secret");
        int size = frame[1] | (frame[2] << 8) | (frame[3] << 16);
        for (int split = 0; split <= size; split++)
        {
            var receiver = new RecordingHeaderReceiver();
            var parser = new HeaderParser(Limits, receiver);
            ParseResult first = parser.Parse(frame.AsMemory(0, split));
            Assert.AreEqual(split, first.BytesConsumed);
            ParseResult second = parser.Parse(frame.AsMemory(split));
            Assert.AreEqual(ParseStatus.Completed, second.Status);
            Assert.AreEqual(size - split, second.BytesConsumed);
            Assert.AreEqual(1, receiver.Count);
            Assert.AreEqual(MessageType.CancelResponse, receiver.Header!.MessageType);
            Assert.AreEqual(0x12345678u, receiver.Header.FlowId);
            Assert.AreEqual((ushort)0xabcd, receiver.Header.MessageId);
            Assert.AreEqual("secret", receiver.Header!.Authorization);
            Assert.AreEqual("arguments", receiver.Header.Payloads[0].Name);
        }

        var reader = new HeaderReader(Limits);
        Assert.AreEqual("x", reader.Read(frame.AsMemory(0, size)).Target);
        Assert.ThrowsExactly<FormatException>(() => reader.Read(frame));
        Assert.ThrowsExactly<FormatException>(() => reader.Read(frame.AsMemory(0, size - 1)));
        var incomplete = new HeaderParser(Limits, new RecordingHeaderReceiver());
        Assert.AreEqual(ParseStatus.NeedMoreData, incomplete.Parse(frame.AsMemory(0, size - 1)).Status);
        Assert.AreEqual(new ParseResult(ParseStatus.Error, 0, ParseError.UnexpectedEnd), incomplete.Finish());
        Assert.AreEqual(new ParseResult(ParseStatus.Error, 0, ParseError.UnexpectedEnd), incomplete.Parse(frame));
        var frameReader = new FrameReader(2);
        Assert.AreSequenceEqual(new byte[] { 1, 2 }, frameReader.Read(new byte[] { 1, 2, 3 }, 2).ToArray());
        Assert.ThrowsExactly<FormatException>(() => frameReader.Read(new byte[] { 1 }, 2));
        Assert.AreEqual("x", Wire.Reader.Read(frame).Target);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-002")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-003")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-004")]
    public void ErrorsAreCodesAndIncompleteEventsRemainTentative()
    {
        byte[] frame = Wire.Frame([("arguments", "cbor", [1, 2, 3])]);
        for (int i = 0; i < frame.Length; i++)
        {
            var receiver = new RecordingMessageReceiver();
            var parser = new MessageParser(Limits, receiver);
            Assert.AreEqual(ParseStatus.NeedMoreData, parser.Parse(frame.AsMemory(0, i)).Status, $"Truncation {i}");
            Assert.AreEqual(new ParseResult(ParseStatus.Error, 0, ParseError.UnexpectedEnd), parser.Finish());
            Assert.AreEqual(new ParseResult(ParseStatus.Error, 0, ParseError.UnexpectedEnd), parser.Parse(frame));
            if (i == frame.Length - 1)
            {
                Assert.IsNotNull(receiver.Header);
                Assert.IsEmpty(receiver.Payloads);
            }
        }

        byte[] invalidVersion = (byte[])frame.Clone();
        invalidVersion[0] = 2;
        byte[] invalidType = (byte[])frame.Clone();
        invalidType[4] = (byte)'x';
        byte[] invalidAscii = (byte[])frame.Clone();
        invalidAscii[43] = 0xff;
        byte[] shortSize = (byte[])frame.Clone();
        shortSize[1] = 3;
        byte[] emptyHeader = (byte[])frame.Clone();
        emptyHeader[1] = 4;
        var cases = new (byte[] Bytes, ParseError Error)[]
        {
            (invalidVersion, ParseError.UnsupportedVersion),
            (invalidType, ParseError.InvalidMessageType),
            (invalidAscii, ParseError.InvalidAscii),
            (shortSize, ParseError.InvalidHeaderSize),
            (emptyHeader, ParseError.InvalidHeader),
            (Wire.Frame(target: ""), ParseError.InvalidTarget),
            (Wire.Frame(headers: [("bad key", "value")]), ParseError.InvalidHeaderName),
            (Wire.Frame(headers: [("x", "one"), ("x", "two")]), ParseError.DuplicateHeaderName),
            (Wire.Frame([("other", "cbor", [])]), ParseError.InvalidArguments),
            (Wire.Frame([("arguments", "cbor", []), ("arguments", "", [])]), ParseError.InvalidPayloadName)
        };
        foreach (var (bytes, expected) in cases)
        {
            var parser = new MessageParser(Limits, new RecordingMessageReceiver());
            ParseResult result = parser.Parse(bytes);
            Assert.AreEqual(ParseStatus.Error, result.Status);
            Assert.AreEqual(expected, result.Error);
            Assert.AreEqual(new ParseResult(ParseStatus.Error, 0, expected), parser.Parse(frame));
            Assert.AreEqual(new ParseResult(ParseStatus.Error, 0, expected), parser.Finish());
        }

        var limited = new MessageParser(new(frame.Length, 8_192, 1, 2), new RecordingMessageReceiver());
        Assert.AreEqual(ParseError.PayloadTooLarge, limited.Parse(frame).Error);
        Assert.AreEqual(ParseError.HeaderTooLarge,
            new MessageParser(new(16_384, 4, 1, 4), new RecordingMessageReceiver()).Parse(frame).Error);
        Assert.AreEqual(ParseError.TooManyPayloads,
            new MessageParser(new(16_384, 8_192, 0, 4), new RecordingMessageReceiver()).Parse(frame).Error);
        Assert.AreEqual(ParseError.MessageTooLarge,
            new MessageParser(new(frame.Length - 1, 8_192, 1, 4), new RecordingMessageReceiver()).Parse(frame).Error);
        var invalid = new HeaderParser(new(-1, 1, 1, 1), new RecordingHeaderReceiver());
        Assert.AreEqual(ParseError.InvalidConfiguration, invalid.Parse(frame).Error);
        Assert.AreEqual(ParseError.InvalidConfiguration, new HeaderParser(Limits, null!).Parse(frame).Error);
        Assert.AreEqual(ParseError.InvalidConfiguration, new MessageParser(Limits, null!).Parse(frame).Error);
        Assert.AreEqual(ParseError.InvalidConfiguration, new FrameParser(1, 1, null!).Parse(frame).Error);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-002")]
    public void ReceiverExceptionsPropagate()
    {
        byte[] frame = Wire.Frame([("arguments", "cbor", [1])]);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            new MessageParser(Limits, new ThrowingReceiver()).Parse(frame));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            new HeaderParser(Limits, new ThrowingReceiver()).Parse(frame));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            new FrameParser(1, 1, new ThrowingReceiver()).Parse(frame));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            new MessageParser(Limits, new ThrowingPayloadReceiver()).Parse(frame));
    }

    private sealed class ThrowingReceiver : IMessageReceiver, IFrameReceiver
    {
        public void OnHeader(MessageHeader header) => throw new InvalidOperationException();
        public void OnFrameChunk(ReadOnlyMemory<byte> chunk) => throw new InvalidOperationException();
        public void OnPayloadStart(PayloadDescriptor payload) => throw new InvalidOperationException();
        public void OnPayloadChunk(ReadOnlyMemory<byte> chunk) => throw new InvalidOperationException();
        public void OnPayloadEnd() => throw new InvalidOperationException();
    }

    private sealed class MessageFrameReceiver(MessageParser parser) : IFrameReceiver
    {
        internal ParseResult Result { get; private set; }
        internal bool HasTrailingBytes { get; private set; }

        public void OnFrameChunk(ReadOnlyMemory<byte> chunk)
        {
            Result = parser.Parse(chunk);
            if (Result.Status == ParseStatus.Completed && Result.BytesConsumed < chunk.Length)
            {
                HasTrailingBytes = true;
            }
        }

    }

    private sealed class ThrowingPayloadReceiver : IMessageReceiver
    {
        public void OnHeader(MessageHeader header) { }
        public void OnPayloadStart(PayloadDescriptor payload) { }
        public void OnPayloadChunk(ReadOnlyMemory<byte> chunk) => throw new InvalidOperationException();
        public void OnPayloadEnd() { }
    }
}
