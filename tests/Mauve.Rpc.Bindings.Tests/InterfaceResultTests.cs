using System.Formats.Cbor;
using Mauve.Rpc.BindingContracts;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Bindings.Tests;

[TestClass]
public sealed class InterfaceResultTests
{
    public TestContext TestContext { get; set; }

    private CancellationTokenSource Timeout()
    {
        var result = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        result.CancelAfter(TimeSpan.FromSeconds(15));
        return result;
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-006")]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-007")]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-009")]
    public async Task ResultsExportDistinctImplementationsWithoutGlobalBinding()
    {
        using var timeout = Timeout();
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token);
        pair.First.BindInterface<ICounterFactory>(new CounterFactory());
        ICounterFactory factory = await pair.Second.QueryInterfaceAsync<ICounterFactory>(timeout.Token);

        ICounter plain = await factory.CreateAsync(10, timeout.Token);
        ICounter offset = await factory.CreateAsync(-5, timeout.Token);
        ICounter second = await factory.CreateAsync(100, timeout.Token);
        ICounter value = await factory.CreateValueAsync(1);

        Assert.AreEqual(11, await plain.NextAsync(1, timeout.Token));
        Assert.AreEqual(12, await plain.NextAsync(1, timeout.Token));
        Assert.AreEqual(-3, await offset.NextAsync(2, timeout.Token));
        Assert.AreEqual(101, await second.NextAsync(1, timeout.Token));
        Assert.AreEqual(2, await value.NextAsync(1, timeout.Token));
        Assert.IsNull(await factory.MaybeCreateAsync(false, timeout.Token));
        Assert.AreEqual(3, await (await factory.MaybeCreateAsync(true, timeout.Token))!.NextAsync(3, timeout.Token));
        await using var call = await factory.CreateWithProgressAsync(7, timeout.Token);
        ICounter progressed = await call.Completion.WaitAsync(timeout.Token);
        Assert.AreEqual(8, await progressed.NextAsync(1, timeout.Token));
        Assert.IsEmpty(pair.Errors);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-008")]
    public async Task ExportLimitIsEnforcedWithOverloadStatus()
    {
        using var timeout = Timeout();
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token, new RpcOptions { MaxInterfaceExports = 2 });
        pair.First.BindInterface<ICounterFactory>(new CounterFactory());
        ICounterFactory factory = await pair.Second.QueryInterfaceAsync<ICounterFactory>(timeout.Token);
        await factory.CreateAsync(1, timeout.Token);
        await factory.CreateAsync(2, timeout.Token);
        var error = await Assert.ThrowsAsync<RpcRemoteException>(() => factory.CreateAsync(3, timeout.Token));
        Assert.AreEqual(503, error.StatusCode);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-008")]
    public async Task ExportsEndWithTheSessionAndProxiesFail()
    {
        using var timeout = Timeout();
        var pair = await BindingTests.Pair.CreateAsync(timeout.Token);
        var factory = new CounterFactory();
        pair.First.BindInterface<ICounterFactory>(factory);
        ICounterFactory proxy = await pair.Second.QueryInterfaceAsync<ICounterFactory>(timeout.Token);
        ICounter counter = await proxy.CreateAsync(1, timeout.Token);
        await pair.First.DisposeAsync();
        try
        {
            await counter.NextAsync(1, timeout.Token);
            Assert.Fail("The call must fail after the exporting session ended.");
        }
        catch (Exception error) when (error is not AssertFailedException && !timeout.IsCancellationRequested)
        {
        }

        try
        {
            await pair.DisposeAsync();
        }
        catch (EndOfStreamException)
        {
            // The surviving peer reports the intentionally closed connection.
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-007")]
    public async Task MalformedReferencesAreRejected()
    {
        using var timeout = Timeout();
        await using var pair = await BindingTests.Pair.CreateAsync(timeout.Token);
        ICounter Read(byte[] bytes) =>
            RpcGenerated.ReadInterface<ICounter>(new RpcCborReader(bytes), pair.First, new RpcBindingOptions());
        foreach (string target in new[] { "/objects/", "/objects/a/b", "/interfaces/x/1", "/builtin/0/queryinterface", "objects/1", "/objects/a b" })
        {
            Assert.Throws<FormatException>(() => Read(Reference("mauve.tests.counter", 1, Schema(), target)), target);
        }

        Assert.Throws<FormatException>(() => Read(Reference("other", 1, Schema(), "/objects/1")));
        Assert.Throws<FormatException>(() => Read(Reference("mauve.tests.counter", 2, Schema(), "/objects/1")));
        Assert.Throws<FormatException>(() => Read(Reference("mauve.tests.counter", 1, new byte[32], "/objects/1")));
        Assert.Throws<FormatException>(() => Read(Reference("mauve.tests.counter", 1, Schema(), "/objects/1", trailing: true)));
        Assert.Throws<FormatException>(() => Read(Reference("mauve.tests.counter", 1, Schema(), "/objects/" + new string('a', 300))));
        Assert.IsNotNull(Read(Reference("mauve.tests.counter", 1, Schema(), "/objects/1_a-B")));
    }

    private static byte[] Schema() => RpcGenerated.Descriptor<ICounter>().Schema;

    private static byte[] Reference(string id, int version, byte[] schema, string target, bool trailing = false)
    {
        var writer = new CborWriter(CborConformanceMode.Strict);
        writer.WriteStartMap(4);
        writer.WriteTextString("id"); writer.WriteTextString(id);
        writer.WriteTextString("version"); writer.WriteInt32(version);
        writer.WriteTextString("schema"); writer.WriteByteString(schema);
        writer.WriteTextString("target"); writer.WriteTextString(target);
        writer.WriteEndMap();
        byte[] encoded = writer.Encode();
        return trailing ? [.. encoded, 0x01] : encoded;
    }

}
