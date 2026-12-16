using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Protocol.Tests;

[TestClass]
public sealed class MessageReaderFuzzTests
{
    [TestMethod]
    [TestProperty("Requirement", "FEAT-0002/FEAT-0002-001")]
    public void MutatedAndRandomFramesNeverProducePartialOrUnexpectedResults()
    {
        const int seed = 0x2a719;
        var random = new Random(seed);
        byte[] valid = Wire.Frame([("arguments", "cbor", [1, 2, 3]), ("data", "", [4])],
            headers: [("x-test", "value")]);
        byte[] chunked = Wire.Frame([("arguments", "cbor", [1, 2, 3]), ("data", "", [4])],
            headers: [("x-test", "value")], chunked: true);
        for (int i = 0; i < 10_000; i++)
        {
            byte[] frame;
            if ((i & 1) == 0)
            {
                frame = (byte[])((i & 2) == 0 ? valid : chunked).Clone();
                int changes = random.Next(1, 5);
                for (int j = 0; j < changes; j++)
                {
                    frame[random.Next(frame.Length)] = (byte)random.Next(256);
                }
            }
            else
            {
                frame = new byte[random.Next(0, 256)];
                random.NextBytes(frame);
            }

            Exception? unexpected = null;
            try
            {
                Message result = Wire.Reader.Read(frame);
                Assert.IsFalse(string.IsNullOrEmpty(result.Target), $"Seed {seed}, case {i}");
                Assert.IsLessThanOrEqualTo(16, result.Payloads.Count, $"Seed {seed}, case {i}");
                Assert.HasCount(result.Payloads.Count, result.Payloads.Select(p => p.Name).Distinct(StringComparer.Ordinal));
                if (result.Payloads.Count > 0)
                {
                    Assert.AreEqual("arguments", result.Payloads[0].Name, $"Seed {seed}, case {i}");
                    Assert.AreEqual("cbor", result.Payloads[0].ContentType, $"Seed {seed}, case {i}");
                }
            }
            catch (FormatException)
            {
                // Rejection is an expected result for malformed input.
            }
            catch (Exception exception) when (exception is not AssertFailedException)
            {
                unexpected = exception;
            }

            if (unexpected is not null)
            {
                throw new AssertFailedException($"Unexpected exception with seed {seed}, case {i}: {Convert.ToHexString(frame)}", unexpected);
            }
        }
    }
}
