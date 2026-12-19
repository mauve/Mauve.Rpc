using System.Formats.Cbor;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Mauve.Rpc.Bindings;
using Mauve.Rpc.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mauve.Rpc.Generators.Tests;

[TestClass]
public sealed class GeneratorTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string Preamble = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using Mauve.Rpc;
        using Mauve.Rpc.Bindings;
        """;

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-002")]
    public void AnalyzerReferenceGeneratesDescriptorInContractAssembly()
    {
        Assert.IsNotNull(typeof(GeneratorTests).Assembly.GetTypes().FirstOrDefault(type =>
            type.BaseType == typeof(RpcInterfaceDescriptor<IFixture>)));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-002")]
    public void EquivalentContractsHaveIdenticalStructuralFingerprints()
    {
        string first = Preamble + """
            namespace One;
            [RpcDataContract] public class Data {
                [RpcMember(2)] public string? Text { get; set; }
                [RpcMember(1)] public int Number { get; set; }
            }

            [RpcInterface("sample", 1)] public interface IApi {
                Task<Data> Z(Data request, CancellationToken token);
                ValueTask A(long value);
            }
            """;
        string second = Preamble + """
            namespace Two;
            [RpcDataContract] public class Renamed {
                [RpcMember(1)] public int Different { get; set; }
                [RpcMember(2)] public string? Other { get; set; }
            }
            [RpcInterface("other", 2)] public interface IAnother {
                Task A(long x);
                Task<Renamed> Z(Renamed x);
            }
            """;
        GeneratorDriverRunResult one = Generate(first, out Compilation firstOutput);
        GeneratorDriverRunResult two = Generate(second, out Compilation secondOutput);
        AssertCompiles(firstOutput);
        AssertCompiles(secondOutput);
        Assert.AreEqual(Fingerprint(one), Fingerprint(two));
        Assert.AreEqual("961cef8fe869e754a7c8cc0a23cb14d1186d76466f4c53a5a29548b97d6913b6", Fingerprint(one));

        GeneratorDriverRunResult changed = Generate(second.Replace("long x", "int x", StringComparison.Ordinal), out _);
        Assert.AreNotEqual(Fingerprint(one), Fingerprint(changed));
        GeneratorDriverRunResult changedNullability = Generate(second.Replace("string? Other", "string Other", StringComparison.Ordinal), out _);
        Assert.AreNotEqual(Fingerprint(one), Fingerprint(changedNullability));

        string enums = Preamble + """
            public enum State : long { None = 0, Ready = 1 }
            [RpcInterface("sample", 1)] public interface IApi { Task<State> A(); }
            """;
        GeneratorDriverRunResult firstEnum = Generate(enums, out _);
        GeneratorDriverRunResult changedEnum = Generate(enums.Replace("Ready = 1", "Ready = 2", StringComparison.Ordinal), out _);
        Assert.AreNotEqual(Fingerprint(firstEnum), Fingerprint(changedEnum));
        GeneratorDriverRunResult aliasEnum = Generate(enums.Replace("Ready = 1", "Ready = 1, Alias = 1", StringComparison.Ordinal), out _);
        Assert.AreEqual(Fingerprint(firstEnum), Fingerprint(aliasEnum));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-002")]
    public void SharedDtoSubgraphsGenerateOneCodecPairPerWireType()
    {
        const int levels = 12;
        string dtos = string.Join(Environment.NewLine, Enumerable.Range(0, levels + 1).Select(level =>
            level == 0
                ? "[RpcDataContract] public class D0 { [RpcMember(1)] public int Value { get; set; } }"
                : "[RpcDataContract] public class D" + level.ToString() + " { [RpcMember(1)] public D" + (level - 1).ToString() +
                    " Left { get; set; } = null!; [RpcMember(2)] public D" + (level - 1).ToString() + " Right { get; set; } = null!; }"));
        string source = Preamble + dtos + Environment.NewLine + """
            [RpcInterface("shared-dtos", 1)] public interface IApi {
                Task<D12> Echo(D12 value);
            }
            """;

        GeneratorDriverRunResult run = Generate(source, out Compilation output);

        AssertCompiles(output);
        string generated = run.GeneratedTrees.Single().ToString();
        Assert.HasCount(levels + 2, Regex.Matches(generated, @"private static void Write\d+\("));
        Assert.HasCount(levels + 2, Regex.Matches(generated, @"private static [^\r\n]+ Read\d+\("));
        Assert.IsLessThan(100_000, generated.Length, "Shared DTO output should remain proportional to the number of wire types.");
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-002")]
    public void SharedDtoCodecsPreserveNullableAndNonNullableModels()
    {
        string source = Preamble + """
            [RpcDataContract] public class Child {
                [RpcMember(1)] public int Value { get; set; }
            }
            [RpcDataContract] public class Root {
                [RpcMember(1)] public Child? Optional { get; set; }
                [RpcMember(2)] public Child Required { get; set; } = null!;
            }
            [RpcInterface("nullable-shared-dto", 1)] public interface IApi {
                Task<Root> Echo(Root value);
            }
            """;

        GeneratorDriverRunResult run = Generate(source, out Compilation output);

        AssertCompiles(output);
        string generated = run.GeneratedTrees.Single().ToString();
        Assert.HasCount(4, Regex.Matches(generated, @"private static void Write\d+\("));
        Assert.HasCount(2, Regex.Matches(generated, @"private static void Write\d+\([^)]*global::Child\?? value\)"));
        StringAssert.Contains(generated, "global::Child? value)");
        StringAssert.Contains(generated, "global::Child value)");
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-002")]
    public void CachedDtoChainsHonorInclusiveNestingDepthLimit()
    {
        GeneratorDriverRunResult atLimit = Generate(ChainedDtoContract(128), out Compilation atLimitOutput);

        Assert.IsFalse(atLimit.Diagnostics.Any(diagnostic => diagnostic.Id == "RPCGEN001"));
        AssertCompiles(atLimitOutput);

        GeneratorDriverRunResult overLimit = Generate(ChainedDtoContract(129), out _);

        Diagnostic diagnostic = overLimit.Diagnostics.Single(d => d.Id == "RPCGEN001");
        StringAssert.Contains(diagnostic.GetMessage(), "nesting depth of 128");
        Assert.IsEmpty(overLimit.GeneratedTrees);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-002")]
    public void ExponentialSharedDtoFingerprintShapeFailsClosedAtComplexityLimit()
    {
        const int levels = 20;
        string dtos = string.Join(Environment.NewLine, Enumerable.Range(0, levels + 1).Select(level =>
            level == 0
                ? "[RpcDataContract] public class D0 { [RpcMember(1)] public int Value { get; set; } }"
                : "[RpcDataContract] public class D" + level.ToString() + " { [RpcMember(1)] public D" + (level - 1).ToString() +
                    " Left { get; set; } = null!; [RpcMember(2)] public D" + (level - 1).ToString() + " Right { get; set; } = null!; }"));
        string source = Preamble + dtos + Environment.NewLine + """
            [RpcInterface("complex-shared-dtos", 1)] public interface IApi {
                Task<D20> Echo(D20 value);
            }
            """;

        GeneratorDriverRunResult run = Generate(source, out _);

        Diagnostic diagnostic = run.Diagnostics.Single(d => d.Id == "RPCGEN001");
        StringAssert.Contains(diagnostic.GetMessage(), "complexity limit of 1,048,576 characters");
        Assert.IsEmpty(run.GeneratedTrees);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-002")]
    public void CodecNamesAndOptionalCancellationTokensDoNotChangeTheContract()
    {
        string source = Preamble + """
            [RpcInterface("names", 1)] public interface IApi {
                Task<int> Write0(int Read1, CancellationToken ct = default);
            }
            """;
        GeneratorDriverRunResult optional = Generate(source, out Compilation output);
        AssertCompiles(output);
        GeneratorDriverRunResult required = Generate(source.Replace("ct = default", "ct", StringComparison.Ordinal), out Compilation requiredOutput);
        AssertCompiles(requiredOutput);
        Assert.AreEqual(Fingerprint(required), Fingerprint(optional));
        string generated = optional.GeneratedTrees.Single().ToString();
        StringAssert.Contains(generated, "global::IApi.@Write0(global::System.Int32 @Read1, global::System.Threading.CancellationToken @ct)");
        Assert.IsFalse(generated.Contains("@ct = default", StringComparison.Ordinal));
        StringAssert.Contains(generated, "WriteStartArray(1)");

        string longRunning = Preamble + """
            [RpcInterface("long-names", 1)] public interface IApi {
                Task<RpcCall<int, long>> Write0(int Read2, CancellationToken ct = default);
            }
            """;
        Generate(longRunning, out Compilation longRunningOutput);
        AssertCompiles(longRunningOutput);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-002")]
    public void UnsupportedSignaturesAndRecursiveContractsReportStableDiagnostics()
    {
        string[] invalid =
        [
            "[RpcInterface(\"x\", 1)] public interface IApi { Task A(); Task A(int x); }",
            "[RpcInterface(\"x\", 1)] public interface IApi { Task A(CancellationToken ct, int x); }",
            "[RpcInterface(\"x\", 1)] public interface IApi { Task A(int x = 1); }",
            "[RpcInterface(\"x\", 1)] public interface IApi { Task? A(); }",
            "[RpcInterface(\"x\", 1)] public interface IApi { Task<int>? A(); }",
            "[RpcInterface(\"x\", 1)] public interface IApi { ValueTask? A(); }",
            "[RpcInterface(\"x\", 1)] public interface IApi { ValueTask<int>? A(); }",
            "[RpcInterface(\"x\", 1)] public interface IApi { Task<RpcCall<int, int>?> A(); }",
            "[RpcInterface(\"x\", 1)] public interface IApi { Task A<T>(); }",
            "[RpcInterface(\"x\", 1)] public interface IApi { int A { get; } }",
            "[RpcInterface(\"x\", 1)] public interface IApi { Task A() => Task.CompletedTask; }",
            "[RpcInterface(\"x\", 1)] public interface IApi<T> { Task A(); }",
            "[RpcDataContract] public class Node { [RpcMember(1)] public Node? Next { get; set; } } [RpcInterface(\"x\", 1)] public interface IApi { Task A(Node x); }",
            "[RpcDataContract] public class Bad { [RpcMember(1)] public int X { get; } public Bad(int x) { X = x; } } [RpcInterface(\"x\", 1)] public interface IApi { Task A(Bad x); }",
            "[RpcDataContract] public struct Bad { [RpcMember(1)] public int X { get; set; } } [RpcInterface(\"x\", 1)] public interface IApi { Task A(Bad x); }",
            "[RpcInterface(\"bad/id\", 1)] public interface IApi { Task A(); }"
        ];
        foreach (string source in invalid)
        {
            GeneratorDriverRunResult run = Generate(Preamble + source, out _);
            Assert.IsTrue(run.Diagnostics.Any(d => d.Id == "RPCGEN001"), source);
            Assert.IsEmpty(run.GeneratedTrees);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-003")]
    public void DtoCodecRoundTripsAndRejectsDuplicateUnknownAndMissingFields()
    {
        string source = Preamble + """
            [RpcDataContract] public class Data {
                [RpcMember(1)] public int Number { get; set; }
                [RpcMember(2)] public string? Text { get; set; }
            }
            [RpcInterface("data", 1)] public interface IApi {
                Task<Data> Echo(Data value);
            }
            """;
        Generate(source, out Compilation output);
        AssertCompiles(output);
        using var stream = new MemoryStream();
        Assert.IsTrue(output.Emit(stream, cancellationToken: TestContext.CancellationToken).Success);
        stream.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(stream);
        Type dto = assembly.GetType("Data")!;
        Type descriptor = assembly.GetTypes().Single(t => t.Name.StartsWith("RpcBinding_", StringComparison.Ordinal));
        MethodInfo read = descriptor.GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .First(m => m.Name.StartsWith("Read", StringComparison.Ordinal) && m.ReturnType == dto);
        MethodInfo write = descriptor.GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .First(m => m.Name.StartsWith("Write", StringComparison.Ordinal) && m.GetParameters()[1].ParameterType == dto);
        object instance = Activator.CreateInstance(dto)!;
        dto.GetProperty("Number")!.SetValue(instance, 42);
        dto.GetProperty("Text")!.SetValue(instance, null);
        var writer = new RpcCborWriter(1024);
        write.Invoke(null, [writer, instance]);
        byte[] encoded = (byte[])typeof(RpcCborWriter).GetMethod("Encode", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(writer, null)!;
        var reader = new RpcCborReader(encoded);
        object roundTrip = read.Invoke(null, [reader])!;
        reader.Complete();
        Assert.AreEqual(42, dto.GetProperty("Number")!.GetValue(roundTrip));
        Assert.IsNull(dto.GetProperty("Text")!.GetValue(roundTrip));

        foreach (byte[] malformed in new byte[][]
        {
            [0xA1, 0x01, 0x01],
            [0xA2, 0x01, 0x01, 0x01, 0x02],
            [0xA2, 0x01, 0x01, 0x03, 0xF6],
            [0xA2, 0x01, 0x1A, 0x80, 0x00, 0x00, 0x00, 0x02, 0xF6],
            [0xA2, 0x01, 0xF6, 0x02, 0xF6]
        })
        {
            TargetInvocationException error = Assert.ThrowsExactly<TargetInvocationException>(() => read.Invoke(null, [new RpcCborReader(malformed)]));
            Assert.IsTrue(error.InnerException is FormatException or CborContentException or OverflowException or InvalidOperationException);
        }

        byte[] trailingBytes = [.. encoded, 0xF6];
        var trailing = new RpcCborReader(trailingBytes);
        read.Invoke(null, [trailing]);
        Assert.ThrowsExactly<FormatException>(trailing.Complete);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-003")]
    public void SupportedCollectionsRecordsAndLongRunningCallsCompile()
    {
        string source = Preamble + """
            public enum State : ulong { Zero = 0, High = ulong.MaxValue }
            [RpcDataContract] public record Item([property: RpcMember(2)] string Name, [property: RpcMember(1)] int? Number);
            [RpcInterface("example", 1)] public interface IApi {
                Task<RpcCall<List<Item?[]>, State>> Start(byte[] data, CancellationToken token);
                ValueTask<int[]> Echo(List<int> values);
                Task<int> Shadows(int session, int target, int options, int __rpcWriter);
                Task Done();
            }
            """;
        Generate(source, out Compilation output);
        AssertCompiles(output);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-003")]
    public void PositionalDtoFromMetadataAssemblyGeneratesCodec()
    {
        MetadataReference dtoAssembly = CompileMetadataReference(Preamble + """
            namespace ExternalContracts;
            [RpcDataContract] public record Item(
                [property: RpcMember(1)] int Number,
                [property: RpcMember(2)] string? Text);
            """);
        string source = Preamble + """
            using ExternalContracts;
            [RpcInterface("external-dto", 1)] public interface IApi {
                Task<Item> Echo(Item value);
            }
            """;

        GeneratorDriverRunResult run = Generate(source, out Compilation output, dtoAssembly);

        Assert.IsFalse(run.Diagnostics.Any(diagnostic => diagnostic.Id == "RPCGEN001"));
        AssertCompiles(output);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-002")]
    public void GeneratedProxyUsesQualifiedExplicitImplementationsForInheritedNameCollisions()
    {
        string source = Preamble + """
            public interface IBaseApi {
                Task Parent(CancellationToken token = default);
            }
            [RpcInterface("proxy-collisions", 1)] public interface IApi : IBaseApi {
                Task Proxy();
                Task session();
                Task target();
                Task options(CancellationToken token = default);
            }
            """;

        GeneratorDriverRunResult run = Generate(source, out Compilation output);

        AssertCompiles(output);
        string generated = run.GeneratedTrees.Single().ToString();
        StringAssert.Contains(generated, "global::IApi.@Proxy()");
        StringAssert.Contains(generated, "global::IApi.@session()");
        StringAssert.Contains(generated, "global::IApi.@target()");
        StringAssert.Contains(generated, "global::IApi.@options(");
        StringAssert.Contains(generated, "global::IBaseApi.@Parent(");
        Assert.IsFalse(generated.Contains(" = default", StringComparison.Ordinal));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-003")]
    public void NestedArrayCodecDecodesElementsAndEmptyArrays()
    {
        string source = Preamble + """
            [RpcInterface("arrays", 1)] public interface IApi {
                Task<int[][]> Echo(int[][] value);
            }
            """;
        Generate(source, out Compilation output);
        AssertCompiles(output);
        using var stream = new MemoryStream();
        Assert.IsTrue(output.Emit(stream, cancellationToken: TestContext.CancellationToken).Success);
        stream.Position = 0;
        Assembly assembly = AssemblyLoadContext.Default.LoadFromStream(stream);
        Type descriptor = assembly.GetTypes().Single(t => t.Name.StartsWith("RpcBinding_", StringComparison.Ordinal));
        MethodInfo read = descriptor.GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .First(m => m.Name.StartsWith("Read", StringComparison.Ordinal) && m.ReturnType == typeof(int[][]));
        var reader = new RpcCborReader(new byte[] { 0x82, 0x82, 0x01, 0x02, 0x80 });
        var result = (int[][])read.Invoke(null, [reader])!;
        reader.Complete();
        Assert.HasCount(2, result);
        Assert.AreSequenceEqual(new[] { 1, 2 }, result[0]);
        Assert.IsEmpty(result[1]);
    }

    private static MetadataReference Reference(string source, bool generate)
    {
        Compilation compilation;
        if (generate)
        {
            Generate(source, out compilation);
        }
        else
        {
            compilation = CreateCompilation(source, new CSharpParseOptions(LanguageVersion.Preview));
        }

        var stream = new MemoryStream();
        Assert.IsTrue(compilation.Emit(stream).Success);
        stream.Position = 0;
        return MetadataReference.CreateFromStream(stream);
    }

    private static CSharpCompilation CreateCompilation(string source, CSharpParseOptions parse, params MetadataReference[] additionalReferences)
    {
        string[] trusted = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var references = trusted.Append(typeof(RpcInterfaceAttribute).Assembly.Location)
            .Append(typeof(RpcSession).Assembly.Location)
            .Append(typeof(Mauve.Rpc.Protocol.Message).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .Concat(additionalReferences);
        return CSharpCompilation.Create("Contract_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parse)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private static GeneratorDriverRunResult Generate(string source, out Compilation output, params MetadataReference[] additionalReferences)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        CSharpCompilation compilation = CreateCompilation(source, parse, additionalReferences);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new InterfaceGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out output, out _);
        return driver.GetRunResult();
    }

    private static string ChainedDtoContract(int dtoCount)
    {
        string dtos = string.Join(Environment.NewLine, Enumerable.Range(0, dtoCount).Select(level =>
            level == 0
                ? "[RpcDataContract] public class D0 { [RpcMember(1)] public int Value { get; set; } }"
                : "[RpcDataContract] public class D" + level.ToString() + " { [RpcMember(1)] public D" + (level - 1).ToString() +
                    " Child { get; set; } = null!; }"));
        string methods = string.Join(Environment.NewLine, Enumerable.Range(0, dtoCount).Select(level =>
            "Task<D" + level.ToString() + "> M" + level.ToString("D3", System.Globalization.CultureInfo.InvariantCulture) + "(D" + level.ToString() + " value);"));
        return Preamble + dtos + Environment.NewLine + "[RpcInterface(\"depth-boundary\", 1)] public interface IApi {" + Environment.NewLine +
            methods + Environment.NewLine + "}";
    }

    private static MetadataReference CompileMetadataReference(string source)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        string[] trusted = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        IEnumerable<MetadataReference> references = trusted.Append(typeof(RpcInterfaceAttribute).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => MetadataReference.CreateFromFile(path));
        CSharpCompilation compilation = CSharpCompilation.Create("Dto_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parse)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var result = compilation.Emit(image);
        Assert.IsTrue(result.Success, string.Join(Environment.NewLine, result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private static void AssertCompiles(Compilation compilation)
    {
        Diagnostic[] errors = [.. compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)];
        Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-006")]
    public void InterfaceResultsGenerateReferencesAndAreOnlyValidAsResults()
    {
        const string Counter = "[RpcInterface(\"counter\", 1)] public interface ICounter { Task A(); } ";
        string source = Preamble + Counter + """
            [RpcInterface("factory", 1)] public interface IFactory {
                Task<ICounter> A();
                ValueTask<ICounter?> B();
                Task<RpcCall<ICounter, int>> C();
            }
            """;
        GeneratorDriverRunResult run = Generate(source, out Compilation output);
        AssertCompiles(output);
        string factory = run.GeneratedTrees.Select(t => t.ToString()).Single(t => t.Contains("\"factory\"", StringComparison.Ordinal));
        StringAssert.Contains(factory, "ReadInterface<global::ICounter>");
        StringAssert.Contains(factory, "ReadNullableInterface<global::ICounter>");
        StringAssert.Contains(factory, "RespondInterfaceAsync");
        StringAssert.Contains(factory, "RunInterfaceAsync");

        string[] invalid =
        [
            Counter + "[RpcInterface(\"x\", 1)] public interface IApi { Task A(ICounter value); }",
            Counter + "[RpcInterface(\"x\", 1)] public interface IApi { Task<RpcCall<int, ICounter>> A(); }",
            Counter + "[RpcDataContract] public class Dto { [RpcMember(1)] public ICounter? Item { get; set; } } [RpcInterface(\"x\", 1)] public interface IApi { Task<Dto> A(); }",
            Counter + "[RpcInterface(\"x\", 1)] public interface IApi { Task<List<ICounter>> A(); }",
            "public interface IPlain { Task A(); } [RpcInterface(\"x\", 1)] public interface IApi { Task<IPlain> A(); }",
            "[RpcInterface(\"gen\", 1)] public interface IGeneric<T> { Task A(); } [RpcInterface(\"x\", 1)] public interface IApi { Task<IGeneric<int>> A(); }"
        ];
        foreach (string bad in invalid)
        {
            Assert.IsTrue(Generate(Preamble + bad, out _).Diagnostics.Any(d => d.Id == "RPCGEN001"), bad);
        }
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-006")]
    public void NullableLongRunningInterfaceResultsCompileWithoutWarnings()
    {
        string source = Preamble + """
            [RpcInterface("counter", 1)] public interface ICounter { Task A(); }
            [RpcInterface("factory", 1)] public interface IFactory {
                Task<RpcCall<ICounter?, int>> A();
                Task<RpcCall<ICounter, int>> B();
            }
            """;
        Generate(source, out Compilation output);
        Diagnostic[] problems = [.. output.GetDiagnostics(TestContext.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning)];
        Assert.IsEmpty(problems, string.Join(Environment.NewLine, problems.Select(d => d.ToString())));
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-006")]
    public void InterfaceResultsFromAssembliesWithoutGeneratedMetadataAreRejected()
    {
        const string Counter = Preamble + "namespace Ext; [RpcInterface(\"counter\", 1)] public interface ICounter { Task A(); }";
        const string Factory = Preamble + "[RpcInterface(\"factory\", 1)] public interface IFactory { Task<Ext.ICounter> A(); }";
        GeneratorDriverRunResult missing = Generate(Factory, out _, Reference(Counter, generate: false));
        Assert.IsTrue(missing.Diagnostics.Any(d => d.Id == "RPCGEN001"));
        Assert.IsEmpty(missing.GeneratedTrees);
        Generate(Factory, out Compilation output, Reference(Counter, generate: true));
        AssertCompiles(output);
    }

    [TestMethod]
    [TestProperty("Requirement", "FEAT-0008/FEAT-0008-006")]
    public void InterfaceResultIdentityAndNullabilityChangeTheFingerprint()
    {
        const string Template = Preamble + """
            [RpcInterface("counter", 1)] public interface ICounter { Task A(); }
            [RpcInterface("counter", 2)] public interface ICounter2 { Task A(); }
            [RpcInterface("factory", 1)] public interface IFactory { Task<ICounter> A(); }
            """;
        string Hash(string source) => Regex.Match(Generate(source, out _).GeneratedTrees.Select(t => t.ToString())
            .Single(t => t.Contains("\"factory\"", StringComparison.Ordinal)), "\"([0-9a-f]{64})\"").Groups[1].Value;
        string baseline = Hash(Template);
        Assert.AreNotEqual(baseline, Hash(Template.Replace("Task<ICounter> A", "Task<ICounter?> A", StringComparison.Ordinal)));
        Assert.AreNotEqual(baseline, Hash(Template.Replace("Task<ICounter> A", "Task<ICounter2> A", StringComparison.Ordinal)));
        Assert.AreNotEqual(baseline, Hash(Template.Replace("Task<ICounter> A", "Task<int> A", StringComparison.Ordinal)));
    }

    private static string Fingerprint(GeneratorDriverRunResult result)
    {
        string generated = result.GeneratedTrees.Single().ToString();
        Match match = Regex.Match(generated, "\"([0-9a-f]{64})\"");
        Assert.IsTrue(match.Success);
        return match.Groups[1].Value;
    }
}

[RpcInterface("generator-fixture", 1)]
internal interface IFixture
{
    ValueTask<int> Echo(int session, int target, int options, int __rpcWriter, CancellationToken cancellationToken);
}
