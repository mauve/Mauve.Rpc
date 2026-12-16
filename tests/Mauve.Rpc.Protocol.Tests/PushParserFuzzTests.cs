using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Protocol.Tests;

[TestClass]
public sealed class PushParserFuzzTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0002/FEAT-0002-001")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-001")]
    [TestProperty("Requirement", "FEAT-0003/FEAT-0003-002")]
    public void RandomAndMutatedInputHasTheSameOutcomeAcrossChunkBoundaries()
    {
        const int seed = 0x613bf;
        var random = new Random(seed);
        var limits = new MessageReaderLimits(1_024, 512, 16, 512);
        byte[] valid = Wire.Frame([("arguments", "cbor", [1, 2, 3]), ("data", "", [4, 5])],
            headers: [("Example", "value")]);
        byte[] chunked = Wire.Frame([("arguments", "cbor", [1, 2, 3]), ("data", "", [4, 5])],
            headers: [("Example", "value")], chunked: true);
        for (int i = 0; i < 5_000; i++)
        {
            byte[] input;
            if ((i & 1) == 0)
            {
                input = (byte[])((i & 2) == 0 ? valid : chunked).Clone();
                for (int j = random.Next(1, 5); j > 0; j--)
                {
                    input[random.Next(input.Length)] = (byte)random.Next(256);
                }
            }
            else
            {
                input = new byte[random.Next(0, 200)];
                random.NextBytes(input);
            }

            var messageOneReceiver = new RecordingMessageReceiver();
            var messageManyReceiver = new RecordingMessageReceiver();
            var messageOne = new MessageParser(limits, messageOneReceiver);
            var messageMany = new MessageParser(limits, messageManyReceiver);
            var one = Feed(input, messageOne.Parse, messageOne.Finish, random, false);
            var many = Feed(input, messageMany.Parse, messageMany.Finish, random, true);
            Assert.AreEqual(one, many, $"Message seed {seed}, case {i}: {Convert.ToHexString(input)}");
            Assert.AreEqual(messageOneReceiver.Header?.Target, messageManyReceiver.Header?.Target);
            Assert.HasCount(messageOneReceiver.Payloads.Count, messageManyReceiver.Payloads);
            for (int j = 0; j < messageOneReceiver.Payloads.Count; j++)
            {
                Assert.AreSequenceEqual(messageOneReceiver.Payloads[j], messageManyReceiver.Payloads[j]);
            }

            var headerOneReceiver = new RecordingHeaderReceiver();
            var headerManyReceiver = new RecordingHeaderReceiver();
            var headerOne = new HeaderParser(limits, headerOneReceiver);
            var headerMany = new HeaderParser(limits, headerManyReceiver);
            one = Feed(input, headerOne.Parse, headerOne.Finish, random, false);
            many = Feed(input, headerMany.Parse, headerMany.Finish, random, true);
            Assert.AreEqual(one, many, $"Header seed {seed}, case {i}: {Convert.ToHexString(input)}");
            Assert.AreEqual(headerOneReceiver.Header?.Target, headerManyReceiver.Header?.Target);
            Assert.AreEqual(headerOneReceiver.Count, headerManyReceiver.Count);

            int frameLength = i % 17 == 0 ? 201 : random.Next(input.Length + 5);
            var frameOneReceiver = new RecordingFrameReceiver();
            var frameManyReceiver = new RecordingFrameReceiver();
            var frameOne = new FrameParser(frameLength, 200, frameOneReceiver);
            var frameMany = new FrameParser(frameLength, 200, frameManyReceiver);
            one = Feed(input, frameOne.Parse, frameOne.Finish, random, false);
            many = Feed(input, frameMany.Parse, frameMany.Finish, random, true);
            (ParseStatus Status, ParseError Error, int Consumed) expected = frameLength > 200
                ? (ParseStatus.Error, ParseError.FrameTooLarge, 0)
                : frameLength <= input.Length
                    ? (ParseStatus.Completed, ParseError.None, frameLength)
                    : (ParseStatus.Error, ParseError.UnexpectedEnd, input.Length);
            string context = $"Frame seed {seed}, case {i}: {Convert.ToHexString(input)}";
            Assert.AreEqual(expected, one, context);
            Assert.AreEqual(expected, many, context);
            byte[] expectedBytes = input[..expected.Consumed];
            Assert.AreSequenceEqual(expectedBytes, frameOneReceiver.Bytes, context);
            Assert.AreSequenceEqual(expectedBytes, frameManyReceiver.Bytes, context);
        }
    }

    private static (ParseStatus Status, ParseError Error, int Consumed) Feed(
        byte[] input, Func<ReadOnlyMemory<byte>, ParseResult> parse, Func<ParseResult> finish, Random random, bool split)
    {
        int offset = 0;
        while (offset < input.Length)
        {
            int length = split ? random.Next(1, Math.Min(input.Length - offset, 9) + 1) : input.Length - offset;
            ParseResult result = parse(input.AsMemory(offset, length));
            Assert.IsGreaterThanOrEqualTo(0, result.BytesConsumed);
            Assert.IsLessThanOrEqualTo(length, result.BytesConsumed);
            offset += result.BytesConsumed;
            if (result.Status != ParseStatus.NeedMoreData)
            {
                return (result.Status, result.Error, offset);
            }

            Assert.AreEqual(length, result.BytesConsumed);
        }

        ParseResult final = finish();
        return (final.Status, final.Error, offset);
    }
}
