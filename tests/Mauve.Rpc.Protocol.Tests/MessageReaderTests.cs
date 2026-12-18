using System.Buffers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text;

namespace Mauve.Rpc.Protocol.Tests;

[TestClass]
public sealed class MessageReaderTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-012")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-013")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-021")]
    public void ReadsAnIndependentlySpecifiedMinimalFrame()
    {
        byte[] frame =
        [
            0x01, 0x18, 0x00, 0x00, 0x72, 0x65, 0x71,
            0, 0, 0, 0, 0, 0, 0x34, 0x12,
            0, 0, 0x01, 0x00, 0x78, 0, 0, 0, 0
        ];
        Message message = Wire.Reader.Read(frame);
        Assert.AreEqual(MessageType.Request, message.MessageType);
        Assert.AreEqual(0u, message.FlowId);
        Assert.AreEqual((ushort)0, message.MessageId);
        Assert.AreEqual((ushort)0x1234, message.StatusCode);
        Assert.AreEqual("x", message.Target);
        Assert.IsEmpty(message.Payloads);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-012")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-021")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-022")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-017")]
    public void ReadsFixedFieldsAndPayloadsWithoutCopying()
    {
        const string trace = "not-a-w3c-trace";
        byte[] frame = Wire.Frame(
            [("arguments", "cbor", [0xff]), ("file", "", [0, 255])],
            type: "res", status: 0xabcd, trace: trace, authorization: "secret");
        Message message = Wire.Reader.Read(frame);
        Assert.AreEqual(MessageType.Response, message.MessageType);
        Assert.AreEqual((ushort)0xabcd, message.StatusCode);
        Assert.AreEqual("x", message.Target);
        Assert.AreEqual("secret", message.Authorization);
        Assert.AreEqual(trace, message.TraceParent);
        Assert.HasCount(2, message.Payloads);
        Assert.AreEqual("arguments", message.Payloads[0].Name);
        Assert.AreEqual("cbor", message.Payloads[0].ContentType);
        Assert.AreEqual("", message.Payloads[1].ContentType);
        Assert.AreSequenceEqual(new byte[] { 0, 255 }, message.Payloads[1].Content.ToArray());

        frame[17] = (byte)'X';
        frame[^1] = 42;
        Assert.AreEqual(trace, message.TraceParent);
        Assert.AreEqual((byte)42, message.Payloads[1].Content.ToArray()[1]);
        Assert.AreEqual(MessageType.Request, Wire.Reader.Read(Wire.Frame()).MessageType);
        Assert.IsEmpty(Wire.Reader.Read(Wire.Frame()).Payloads);
        Assert.AreEqual(ushort.MaxValue, Wire.Reader.Read(Wire.Frame(status: ushort.MaxValue)).StatusCode);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-012")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-013")]
    public void RejectsTruncationAndIncorrectFrameAndHeaderBoundaries()
    {
        byte[] frame = Wire.Frame([("arguments", "cbor", [1, 2]), ("file", "", [3])],
            headers: [("Name", "value")]);
        for (int i = 0; i < frame.Length; i++)
        {
            byte[] truncated = frame[..i];
            Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(truncated), $"Truncation at {i}");
        }

        Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(new byte[] { 2 }));
        byte[] trailing = [.. frame, 0];
        Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(trailing));
        int size = frame[1] | (frame[2] << 8) | (frame[3] << 16);
        foreach (int changed in new[] { 0, 3, size - 1, size + 1, frame.Length + 1 })
        {
            byte[] invalid = (byte[])frame.Clone();
            invalid[1] = (byte)changed;
            invalid[2] = (byte)(changed >> 8);
            invalid[3] = (byte)(changed >> 16);
            Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(invalid), $"Header size {changed}");
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-013")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-021")]
    public void UsesLittleEndianLengthsAndRejectsInvalidAsciiAndFixedFields()
    {
        byte[] frame = Wire.Frame(status: 0x1234, target: new string('x', 256));
        Assert.AreEqual((byte)0, frame[17]);
        Assert.AreEqual((byte)1, frame[18]);
        Assert.AreEqual((byte)0x34, frame[13]);
        Assert.AreEqual((byte)0x12, frame[14]);
        Assert.AreEqual((ushort)0x1234, Wire.Reader.Read(frame).StatusCode);
        Assert.AreEqual(256, Wire.Reader.Read(frame).Target.Length);

        byte[] maxString = Wire.Frame(target: new string('a', ushort.MaxValue));
        var reader = new MessageReader(new(100_000, 100_000, 0, 0));
        Assert.AreEqual(ushort.MaxValue, reader.Read(maxString).Target.Length);
        Assert.AreEqual((byte)1, maxString[3]);

        byte[] invalidAscii = Wire.Frame();
        invalidAscii[19] = 0x80;
        Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(invalidAscii));
        Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(Wire.Frame(type: "abc")));
        Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(Wire.Frame(target: "")));
        Assert.AreEqual("", Wire.Reader.Read(Wire.Frame()).Authorization);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-012")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-020")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-021")]
    public void ReadsAllMessageTypesAndIdentifierBoundaries()
    {
        var messageTypes = new (string Token, MessageType Type)[]
        {
            ("req", MessageType.Request),
            ("res", MessageType.Response),
            ("not", MessageType.Notification),
            ("can", MessageType.Cancel),
            ("crs", MessageType.CancelResponse)
        };

        foreach (var (token, type) in messageTypes)
        {
            Message message = Wire.Reader.Read(Wire.Frame(
                type: token, flowId: uint.MaxValue, messageId: ushort.MaxValue));
            Assert.AreEqual(type, message.MessageType);
            Assert.AreEqual(uint.MaxValue, message.FlowId);
            Assert.AreEqual(ushort.MaxValue, message.MessageId);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-013")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-020")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-022")]
    public void ReadsVariableLengthAsciiTraceparentAndRejectsMalformedValues()
    {
        string[] values =
        {
            "",
            "not-w3c",
            "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01-extra"
        };
        foreach (string value in values)
        {
            byte[] frame = Wire.Frame(trace: value, flowId: 0x12345678, messageId: 0xabcd);
            Message message = Wire.Reader.Read(frame);
            int headerSize = frame[1] | (frame[2] << 8) | (frame[3] << 16);
            MessageHeader header = new HeaderReader(new(16_384, 8_192, 16, 8_192))
                .Read(frame.AsMemory(0, headerSize));
            Assert.AreEqual(value, message.TraceParent);
            Assert.AreEqual(value, header.TraceParent);
            Assert.AreEqual(0x12345678u, message.FlowId);
            Assert.AreEqual((ushort)0xabcd, message.MessageId);
        }

        byte[] truncated = Wire.Frame(trace: "private");
        truncated[15] = 0xff;
        truncated[16] = 0xff;
        Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(truncated));

        byte[] nonAscii = Wire.Frame(trace: "private");
        nonAscii[17] = 0xff;
        Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(nonAscii));
    }

    [TestMethod]
    [DataRow("req", MessageType.Request)]
    [DataRow("res", MessageType.Response)]
    [DataRow("not", MessageType.Notification)]
    [DataRow("can", MessageType.Cancel)]
    [DataRow("crs", MessageType.CancelResponse)]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-021")]
    public void MessageTypeHelpersRoundTripWireTokens(string token, MessageType type)
    {
        Assert.AreEqual(token, MessageTypeCodec.ToString(type));
        Assert.AreEqual(type, MessageTypeCodec.Parse(token));
        Assert.IsTrue(MessageTypeCodec.TryParse(token, out MessageType parsed));
        Assert.AreEqual(type, parsed);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-021")]
    public void MessageTypeHelpersRejectInvalidTokensAndValues()
    {
        foreach (string token in new[] { "", "REQ", "req ", "abc", "r\u00e9q" })
        {
            Assert.IsFalse(MessageTypeCodec.TryParse(token, out _));
            Assert.ThrowsExactly<FormatException>(() => MessageTypeCodec.Parse(token));
        }

        Assert.IsFalse(MessageTypeCodec.TryParse(null, out _));
        Assert.ThrowsExactly<ArgumentNullException>(() => MessageTypeCodec.Parse(null!));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => MessageTypeCodec.ToString((MessageType)99));
        byte[] frame = Wire.Frame();
        frame[4] = 0xff;
        Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(frame));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-013")]
    public void RejectsNonAsciiInEveryStringField()
    {
        byte[] frame = Wire.Frame([("arguments", "cbor", []), ("Other-Payload", "Other-Type", [])],
            trace: "Trace-Value", target: "Target-Name", authorization: "Auth-Value",
            headers: [("Custom-Key", "Custom-Value")]);
        foreach (string field in new[]
        {
            "Trace-Value", "Target-Name", "Auth-Value", "Custom-Key", "Custom-Value",
            "arguments", "cbor", "Other-Payload", "Other-Type"
        })
        {
            byte[] invalid = (byte[])frame.Clone();
            int offset = invalid.AsSpan().IndexOf(Encoding.ASCII.GetBytes(field));
            Assert.IsGreaterThanOrEqualTo(0, offset);
            invalid[offset] = 0xff;
            Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(invalid), field);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-016")]
    public void AppliesCustomHeaderNameRulesAndCaseInsensitiveLastValue()
    {
        Message message = Wire.Reader.Read(Wire.Frame(headers: [("Name", "first"), ("name", "last"), ("x-ok", "")]));
        Assert.AreEqual("last", message.Headers["NAME"]);
        Assert.AreEqual("", message.Headers["X-OK"]);
        foreach (string key in new[] { "", "bad key", "a:b" })
        {
            Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(Wire.Frame(headers: [(key, "value")])));
        }

        Assert.ThrowsExactly<FormatException>(() =>
            Wire.Reader.Read(Wire.Frame(headers: [("key", "one"), ("key", "two")])));

        byte[] invalidValue = Wire.Frame(headers: [("key", "z")]);
        invalidValue[^2] = 0xff;
        Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(invalidValue));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-017")]
    public void EnforcesArgumentsDescriptorAndUniquePayloadNames()
    {
        Message omitted = Wire.Reader.Read(Wire.Frame([("arguments", "cbor", []), ("File", "", [1]), ("file", "raw", [])]));
        Assert.AreEqual(0L, omitted.Payloads[0].Content.Length);
        Assert.HasCount(3, omitted.Payloads);
        foreach (var payloads in new (string Name, string ContentType, byte[] Content)[][]
        {
            [("other", "cbor", [])],
            [("arguments", "", [])],
            [("arguments", "CBOR", [])],
            [("arguments", "cbor", []), ("", "", [])],
            [("arguments", "cbor", []), ("arguments", "", [])]
        })
        {
            Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(Wire.Frame(payloads)));
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-013")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-018")]
    public void EnforcesConfiguredLimitsBeforeReadingPayloads()
    {
        byte[] frame = Wire.Frame([("arguments", "cbor", [1, 2])]);
        int headerSize = frame[1] | (frame[2] << 8) | (frame[3] << 16);
        Assert.HasCount(1, new MessageReader(new(frame.Length, headerSize, 1, 2)).Read(frame).Payloads);
        foreach (var limits in new MessageReaderLimits[]
        {
            new(frame.Length - 1, headerSize, 1, 2), new(frame.Length, headerSize - 1, 1, 2),
            new(frame.Length, headerSize, 0, 2), new(frame.Length, headerSize, 1, 1)
        })
        {
            Assert.ThrowsExactly<FormatException>(() => new MessageReader(limits).Read(frame));
        }

        byte[] oversized = (byte[])frame.Clone();
        Array.Fill(oversized, (byte)0xff, headerSize + 1, 4);
        Assert.ThrowsExactly<FormatException>(() => Wire.Reader.Read(oversized));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MessageReader(new(-1, 1, 1, 1)));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-013")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-017")]
    public void ReadsLittleEndianUint32PayloadSizes()
    {
        byte[] content = new byte[65_537];
        content[^1] = 123;
        byte[] frame = Wire.Frame([("arguments", "cbor", content)]);
        int headerSize = frame[1] | (frame[2] << 8) | (frame[3] << 16);
        Assert.AreSequenceEqual(new byte[] { 1, 0, 1, 0 }, frame[(headerSize + 1)..(headerSize + 5)]);
        var reader = new MessageReader(new(frame.Length, frame.Length, 1, content.Length));
        Payload payload = reader.Read(frame).Payloads[0];
        Assert.AreEqual((long)content.Length, payload.Content.Length);
        Assert.AreEqual((byte)123, payload.Content.ToArray()[^1]);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-017")]
    [TestProperty("Requirement", "FEAT-0001/FEAT-0001-018")]
    public void AcceptsTheMaximumBytePayloadCount()
    {
        var payloads = new (string Name, string ContentType, byte[] Content)[255];
        payloads[0] = ("arguments", "cbor", []);
        for (int i = 1; i < payloads.Length; i++)
        {
            payloads[i] = ($"p{i}", "", []);
        }

        byte[] frame = Wire.Frame(payloads);
        var reader = new MessageReader(new(16_384, 16_384, 255, 0));
        Assert.HasCount(255, reader.Read(frame).Payloads);
    }
}
