using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Mauve.Rpc.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class InterfaceGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor InvalidContract = new(
        "RPCGEN001", "Unsupported RPC contract", "{0}", "Mauve.Rpc", DiagnosticSeverity.Error, true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<INamedTypeSymbol> contracts = context.SyntaxProvider.ForAttributeWithMetadataName(
            "Mauve.Rpc.Bindings.RpcInterfaceAttribute",
            static (node, _) => node is InterfaceDeclarationSyntax,
            static (attributeContext, _) => (INamedTypeSymbol)attributeContext.TargetSymbol);
        context.RegisterSourceOutput(contracts, static (production, contract) =>
        {
            try
            {
                var model = new Contract(contract);
                production.AddSource(model.HintName, SourceText.From(model.Emit(), Encoding.UTF8));
            }
            catch (ContractException exception)
            {
                production.ReportDiagnostic(Diagnostic.Create(InvalidContract, exception.Location ?? contract.Locations.FirstOrDefault(), exception.Message));
            }
        });
    }

    private sealed class ContractException : Exception
    {
        internal ContractException(string message, ISymbol? symbol = null) : base(message) => Location = symbol?.Locations.FirstOrDefault();
        internal Location? Location { get; }
    }

    private sealed class WireType
    {
        internal WireType(ITypeSymbol symbol, string kind, bool nullable = false)
        {
            Symbol = symbol;
            Kind = kind;
            Nullable = nullable;
        }

        internal ITypeSymbol Symbol { get; }
        internal string Kind { get; }
        internal bool Nullable { get; }
        internal WireType? Element { get; set; }
        internal List<Member> Members { get; } = new();
        internal bool Positional { get; set; }
        internal int Index { get; set; }
        internal int NestingDepth { get; set; }
        internal string InterfaceId { get; set; } = "";
        internal int InterfaceVersion { get; set; }
    }

    private sealed class Member
    {
        internal Member(IPropertySymbol property, int id, WireType type)
        {
            Property = property;
            Id = id;
            Type = type;
        }

        internal IPropertySymbol Property { get; }
        internal int Id { get; }
        internal WireType Type { get; }
    }

    private sealed class Method
    {
        internal Method(IMethodSymbol symbol) => Symbol = symbol;
        internal IMethodSymbol Symbol { get; }
        internal List<WireType> Arguments { get; } = new();
        internal WireType? Result { get; set; }
        internal WireType? Progress { get; set; }
        internal bool HasToken { get; set; }
        internal bool IsValueTask { get; set; }
    }

    private sealed class Contract
    {
        private const int MaxWireTypes = 4096;
        private const int MaxNestingDepth = 128;
        private const int MaxFingerprintCharacters = 1_048_576;
        private static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        private readonly INamedTypeSymbol symbol;
        private readonly List<WireType> types = new();
        private readonly List<Method> methods = new();
        private readonly HashSet<ITypeSymbol> visiting = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<ITypeSymbol, WireType> parsedTypes = new(SymbolEqualityComparer.IncludeNullability);
        private readonly Dictionary<WireType, string> shapes = new();
        private int shapeCharacters;
        private readonly string id;
        private readonly int version;
        private readonly string generatedName;

        internal Contract(INamedTypeSymbol symbol)
        {
            this.symbol = symbol;
            if (symbol.TypeKind != TypeKind.Interface || symbol.IsGenericType || !Accessible(symbol))
            {
                throw new ContractException("RPC interfaces must be non-generic and accessible from generated code.", symbol);
            }

            AttributeData attribute = symbol.GetAttributes().First(a => a.AttributeClass?.ToDisplayString() == "Mauve.Rpc.Bindings.RpcInterfaceAttribute");
            id = attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string ?? "" : "";
            version = attribute.ConstructorArguments.Length > 1 && attribute.ConstructorArguments[1].Value is int value ? value : 0;
            if (id.Length is < 1 or > 128 || id.Any(c => !IsIdCharacter(c)) || version <= 0)
            {
                throw new ContractException("RPC interface identity must be a nonempty ASCII token (at most 128 characters) and version must be positive.", symbol);
            }

            var all = new[] { symbol }.Concat(symbol.AllInterfaces).ToArray();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (INamedTypeSymbol iface in all)
            {
                if (iface.IsGenericType || !Accessible(iface))
                {
                    throw new ContractException("Inherited RPC interfaces must be non-generic and accessible.", iface);
                }

                foreach (ISymbol member in iface.GetMembers())
                {
                    if (member is not IMethodSymbol method || method.MethodKind != MethodKind.Ordinary)
                    {
                        if (member is IPropertySymbol || member is IEventSymbol)
                        {
                            throw new ContractException("RPC interfaces cannot contain properties or events.", member);
                        }
                        continue;
                    }

                    if (method.Name.Length == 0 || method.Name.Any(c => !IsMethodCharacter(c)) || !names.Add(method.Name) || method.IsStatic || !method.IsAbstract || method.IsGenericMethod || method.ReturnsByRef || method.ReturnsByRefReadonly || method.DeclaredAccessibility != Accessibility.Public)
                    {
                        throw new ContractException("RPC methods must be public, abstract, non-generic and have unique names.", method);
                    }
                    methods.Add(ParseMethod(method));
                }
            }
            methods.Sort((a, b) => StringComparer.Ordinal.Compare(a.Symbol.Name, b.Symbol.Name));
            if (methods.Count == 0)
            {
                throw new ContractException("RPC interfaces must contain at least one method.", symbol);
            }
            generatedName = GeneratedName(symbol);
        }

        private static string GeneratedName(INamedTypeSymbol symbol) =>
            "RpcBinding_" + Hash(symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Substring(0, 24);

        internal string HintName => generatedName + ".g.cs";
        private static bool IsIdCharacter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '.' or '_' or '-';
        private static bool IsMethodCharacter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
        private static string TypeName(ITypeSymbol type) => type.ToDisplayString(TypeFormat);
        private static string Identifier(string name) => "@" + name;
        private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, true);
        private static bool Accessible(INamedTypeSymbol symbol)
        {
            for (INamedTypeSymbol? current = symbol; current is not null; current = current.ContainingType)
            {
                if (current.IsFileLocal || current.IsGenericType || (current.DeclaredAccessibility != Accessibility.Public && current.DeclaredAccessibility != Accessibility.Internal))
                {
                    return false;
                }
            }
            return true;
        }

        private Method ParseMethod(IMethodSymbol method)
        {
            var result = new Method(method);
            foreach (IParameterSymbol parameter in method.Parameters)
            {
                if (parameter.RefKind != RefKind.None || parameter.IsParams)
                {
                    throw new ContractException("RPC parameters cannot be ref, out, in, or params.", parameter);
                }
                if (parameter.Type.ToDisplayString() == "System.Threading.CancellationToken")
                {
                    if (result.HasToken || parameter.Ordinal != method.Parameters.Length - 1)
                    {
                        throw new ContractException("CancellationToken must occur at most once and be the final parameter.", parameter);
                    }
                    result.HasToken = true;
                }
                else
                {
                    if (parameter.IsOptional)
                    {
                        throw new ContractException("Only a final CancellationToken can be optional.", parameter);
                    }
                    result.Arguments.Add(ParseType(parameter.Type));
                }
            }

            if (method.ReturnType is not INamedTypeSymbol returnType)
            {
                throw new ContractException("RPC methods must return Task or ValueTask.", method);
            }
            if (returnType.NullableAnnotation == NullableAnnotation.Annotated || returnType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                throw new ContractException("RPC Task and ValueTask return wrappers cannot be nullable.", method);
            }
            string definition = returnType.OriginalDefinition.ToDisplayString();
            result.IsValueTask = definition is "System.Threading.Tasks.ValueTask" or "System.Threading.Tasks.ValueTask<TResult>";
            if (definition is not ("System.Threading.Tasks.Task" or "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask" or "System.Threading.Tasks.ValueTask<TResult>"))
            {
                throw new ContractException("RPC methods must return Task or ValueTask.", method);
            }
            if (returnType.TypeArguments.Length == 1)
            {
                ITypeSymbol inner = returnType.TypeArguments[0];
                if (inner is INamedTypeSymbol named && named.OriginalDefinition.ToDisplayString() == "Mauve.Rpc.Bindings.RpcCall<TResult, TProgress>")
                {
                    if (named.NullableAnnotation == NullableAnnotation.Annotated)
                    {
                        throw new ContractException("RPC long-running call handles cannot be nullable.", method);
                    }
                    if (result.IsValueTask)
                    {
                        throw new ContractException("Long-running RPC methods must return Task<RpcCall<TResult,TProgress>>.", method);
                    }
                    result.Result = ParseResult(named.TypeArguments[0]);
                    result.Progress = ParseType(named.TypeArguments[1]);
                }
                else
                {
                    result.Result = ParseResult(inner);
                }
            }
            return result;
        }

        private readonly Dictionary<ITypeSymbol, WireType> interfaceResults = new(SymbolEqualityComparer.IncludeNullability);

        // Interface-valued results are exported by reference; they are valid only as a method result.
        private WireType ParseResult(ITypeSymbol type)
        {
            if (type is not INamedTypeSymbol { TypeKind: TypeKind.Interface } named ||
                !HasAttribute(named, "Mauve.Rpc.Bindings.RpcInterfaceAttribute"))
            {
                return ParseType(type);
            }

            if (interfaceResults.TryGetValue(type, out WireType? existing))
            {
                return existing;
            }

            if (named.IsGenericType || !Accessible(named))
            {
                throw new ContractException("RPC interface results must be non-generic and accessible from generated code.", named);
            }

            // An interface from another assembly must already carry generated metadata; one in this assembly is generated alongside.
            if (!SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, symbol.ContainingAssembly) &&
                named.ContainingAssembly.GetTypeByMetadataName("Mauve.Rpc.Generated." + GeneratedName(named)) is null)
            {
                throw new ContractException("RPC interface results from another assembly require generated RPC binding metadata in that assembly.", named);
            }

            AttributeData attribute = named.GetAttributes().First(a => a.AttributeClass?.ToDisplayString() == "Mauve.Rpc.Bindings.RpcInterfaceAttribute");
            string resultId = attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string ?? "" : "";
            int resultVersion = attribute.ConstructorArguments.Length > 1 && attribute.ConstructorArguments[1].Value is int number ? number : 0;
            if (resultId.Length is < 1 or > 128 || resultId.Any(c => !IsIdCharacter(c)) || resultVersion <= 0)
            {
                throw new ContractException("RPC interface identity must be a nonempty ASCII token (at most 128 characters) and version must be positive.", named);
            }

            var wire = new WireType(type, "iface", type.NullableAnnotation == NullableAnnotation.Annotated)
            {
                InterfaceId = resultId,
                InterfaceVersion = resultVersion
            };
            if (types.Count >= MaxWireTypes)
            {
                throw new ContractException("RPC contract exceeds the supported limit of " + MaxWireTypes.ToString(CultureInfo.InvariantCulture) + " distinct wire types.", type);
            }
            wire.Index = types.Count;
            types.Add(wire);
            interfaceResults.Add(type, wire);
            return wire;
        }

        private WireType ParseType(ITypeSymbol type, int depth = 0)
        {
            if (depth > MaxNestingDepth)
            {
                throw new ContractException("RPC contract exceeds the supported nesting depth of " + MaxNestingDepth.ToString(CultureInfo.InvariantCulture) + ".", type);
            }
            if (parsedTypes.TryGetValue(type, out WireType? existing))
            {
                if (existing.NestingDepth > MaxNestingDepth - depth)
                {
                    throw new ContractException("RPC contract exceeds the supported nesting depth of " + MaxNestingDepth.ToString(CultureInfo.InvariantCulture) + ".", type);
                }
                return existing;
            }
            if (type is INamedTypeSymbol nullable && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                return Add(new WireType(type, "nullable", true) { Element = ParseType(nullable.TypeArguments[0], depth + 1) });
            }
            bool isNullable = type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated;
            string kind = type.SpecialType switch
            {
                SpecialType.System_Boolean => "bool",
                SpecialType.System_SByte => "sbyte",
                SpecialType.System_Byte => "byte",
                SpecialType.System_Int16 => "short",
                SpecialType.System_UInt16 => "ushort",
                SpecialType.System_Int32 => "int",
                SpecialType.System_UInt32 => "uint",
                SpecialType.System_Int64 => "long",
                SpecialType.System_UInt64 => "ulong",
                SpecialType.System_Char => "char",
                SpecialType.System_Single => "float",
                SpecialType.System_Double => "double",
                SpecialType.System_String => "string",
                _ => ""
            };
            if (kind.Length != 0)
            {
                return Add(new WireType(type, kind, isNullable));
            }
            if (type is IArrayTypeSymbol array && array.Rank == 1 && array.IsSZArray)
            {
                return Add(new WireType(type, array.ElementType.SpecialType == SpecialType.System_Byte ? "bytes" : "array", isNullable)
                {
                    Element = array.ElementType.SpecialType == SpecialType.System_Byte ? null : ParseType(array.ElementType, depth + 1)
                });
            }
            if (type is INamedTypeSymbol named)
            {
                if (named.TypeKind == TypeKind.Enum && Accessible(named))
                {
                    return Add(new WireType(type, "enum") { Element = ParseType(named.EnumUnderlyingType!, depth + 1) });
                }
                if (named.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.List<T>")
                {
                    return Add(new WireType(type, "list", isNullable) { Element = ParseType(named.TypeArguments[0], depth + 1) });
                }
                if (named.TypeKind == TypeKind.Class && !named.IsAbstract && Accessible(named) && HasAttribute(named, "Mauve.Rpc.Bindings.RpcDataContractAttribute"))
                {
                    if (!visiting.Add(named))
                    {
                        throw new ContractException("Recursive RPC data contracts are not supported.", named);
                    }
                    try
                    {
                        return ParseDto(named, isNullable, depth);
                    }
                    finally
                    {
                        visiting.Remove(named);
                    }
                }
            }
            throw new ContractException("Unsupported RPC wire type: " + TypeName(type), type);
        }

        private WireType ParseDto(INamedTypeSymbol type, bool nullable, int depth)
        {
            var wire = new WireType(type, "dto", nullable);
            var ids = new HashSet<int>();
            if (type.GetMembers().OfType<IFieldSymbol>().Any(f => f.IsRequired))
            {
                throw new ContractException("RPC DTOs cannot have required fields.", type);
            }
            foreach (IPropertySymbol property in type.GetMembers().OfType<IPropertySymbol>())
            {
                AttributeData? attribute = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Mauve.Rpc.Bindings.RpcMemberAttribute");
                if (attribute is null)
                {
                    if (property.IsRequired)
                    {
                        throw new ContractException("Required DTO properties must be RPC members.", property);
                    }
                    continue;
                }
                int id = attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is int number ? number : 0;
                if (id <= 0 || !ids.Add(id) || property.IsStatic || property.IsIndexer || property.GetMethod?.DeclaredAccessibility != Accessibility.Public)
                {
                    throw new ContractException("RPC data members require unique positive IDs and public readable instance properties.", property);
                }
                wire.Members.Add(new Member(property, id, ParseType(property.Type, depth + 1)));
            }
            if (type.BaseType is { SpecialType: not SpecialType.System_Object })
            {
                throw new ContractException("RPC DTOs cannot inherit from another DTO.", type);
            }
            wire.Members.Sort((a, b) => a.Id.CompareTo(b.Id));
            bool noarg = type.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public);
            bool writable = wire.Members.All(m => m.Property.SetMethod?.DeclaredAccessibility == Accessibility.Public);
            if (!noarg || !writable)
            {
                if (!type.IsRecord)
                {
                    throw new ContractException("RPC DTOs require a public parameterless constructor and writable members or a matching positional record constructor.", type);
                }

                List<Member>? ordered = null;
                foreach (IMethodSymbol constructor in type.InstanceConstructors)
                {
                    if (constructor.DeclaredAccessibility != Accessibility.Public || constructor.Parameters.Length != wire.Members.Count)
                    {
                        continue;
                    }

                    var candidate = new List<Member>(constructor.Parameters.Length);
                    var matched = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
                    bool matches = true;
                    foreach (IParameterSymbol parameter in constructor.Parameters)
                    {
                        Member? member = wire.Members.FirstOrDefault(m =>
                            m.Property.Name == parameter.Name &&
                            SymbolEqualityComparer.IncludeNullability.Equals(parameter.Type, m.Property.Type));
                        if (member is null || !matched.Add(member.Property))
                        {
                            matches = false;
                            break;
                        }
                        candidate.Add(member);
                    }

                    if (matches)
                    {
                        ordered = candidate;
                        break;
                    }
                }
                if (ordered is null)
                {
                    throw new ContractException("The positional record constructor must be public and match all RPC members.", type);
                }
                wire.Positional = true;
                positional.Add(wire, ordered);
            }
            return Add(wire);
        }

        private readonly Dictionary<WireType, List<Member>> positional = new();
        private static bool HasAttribute(ISymbol symbol, string name) => symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == name);
        private WireType Add(WireType type)
        {
            if (type.Element is not null)
            {
                type.NestingDepth = type.Element.NestingDepth + 1;
            }
            foreach (Member member in type.Members)
            {
                type.NestingDepth = Math.Max(type.NestingDepth, member.Type.NestingDepth + 1);
            }
            if (type.NestingDepth > MaxNestingDepth)
            {
                throw new ContractException("RPC contract exceeds the supported nesting depth of " + MaxNestingDepth.ToString(CultureInfo.InvariantCulture) + ".", type.Symbol);
            }
            if (types.Count >= MaxWireTypes)
            {
                throw new ContractException("RPC contract exceeds the supported limit of " + MaxWireTypes.ToString(CultureInfo.InvariantCulture) + " distinct wire types.", type.Symbol);
            }
            type.Index = types.Count;
            types.Add(type);
            parsedTypes.Add(type.Symbol, type);
            return type;
        }

        private static string Hash(string value)
        {
            using SHA256 sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(value)).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        private string Shape(WireType type, int depth = 0)
        {
            if (depth > MaxNestingDepth || type.NestingDepth > MaxNestingDepth - depth)
            {
                throw new ContractException("RPC schema fingerprint exceeds the supported nesting depth of " + MaxNestingDepth.ToString(CultureInfo.InvariantCulture) + ".", type.Symbol);
            }
            if (shapes.TryGetValue(type, out string? existing))
            {
                return existing;
            }

            var builder = new StringBuilder();
            if (type.Nullable)
            {
                AppendShape(builder, "nullable(", type.Symbol);
            }
            switch (type.Kind)
            {
                case "nullable":
                    AppendShape(builder, Shape(type.Element!, depth + 1), type.Symbol);
                    break;
                case "array":
                case "list":
                    AppendShape(builder, "array(", type.Symbol);
                    AppendShape(builder, Shape(type.Element!, depth + 1), type.Symbol);
                    AppendShape(builder, ")", type.Symbol);
                    break;
                case "enum":
                    AppendShape(builder, "enum(", type.Symbol);
                    AppendShape(builder, Shape(type.Element!, depth + 1), type.Symbol);
                    AppendShape(builder, ":", type.Symbol);
                    var values = new SortedSet<string>(StringComparer.Ordinal);
                    int enumCharacters = 0;
                    foreach (IFieldSymbol field in ((INamedTypeSymbol)type.Symbol).GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue))
                    {
                        string value = Convert.ToString(field.ConstantValue, CultureInfo.InvariantCulture)!;
                        if (values.Add(value))
                        {
                            enumCharacters += value.Length;
                            if (enumCharacters > MaxFingerprintCharacters)
                            {
                                throw FingerprintComplexityException(type.Symbol);
                            }
                        }
                    }
                    bool first = true;
                    foreach (string value in values)
                    {
                        if (!first)
                        {
                            AppendShape(builder, ",", type.Symbol);
                        }
                        AppendShape(builder, value, type.Symbol);
                        first = false;
                    }
                    AppendShape(builder, ")", type.Symbol);
                    break;
                case "dto":
                    AppendShape(builder, "map(", type.Symbol);
                    for (int i = 0; i < type.Members.Count; i++)
                    {
                        if (i != 0)
                        {
                            AppendShape(builder, ",", type.Symbol);
                        }
                        Member member = type.Members[i];
                        AppendShape(builder, member.Id.ToString(CultureInfo.InvariantCulture), type.Symbol);
                        AppendShape(builder, ":", type.Symbol);
                        AppendShape(builder, Shape(member.Type, depth + 1), type.Symbol);
                    }
                    AppendShape(builder, ")", type.Symbol);
                    break;
                case "iface":
                    AppendShape(builder, "iface(" + type.InterfaceId.Length.ToString(CultureInfo.InvariantCulture) + ":" + type.InterfaceId + "," +
                        type.InterfaceVersion.ToString(CultureInfo.InvariantCulture) + ")", type.Symbol);
                    break;
                default:
                    AppendShape(builder, type.Kind, type.Symbol);
                    break;
            }
            if (type.Nullable)
            {
                AppendShape(builder, ")", type.Symbol);
            }
            if (shapeCharacters > MaxFingerprintCharacters - builder.Length)
            {
                throw FingerprintComplexityException(type.Symbol);
            }
            string shape = builder.ToString();
            shapeCharacters += shape.Length;
            shapes.Add(type, shape);
            return shape;
        }

        private static void AppendShape(StringBuilder builder, string value, ISymbol symbol)
        {
            if (value.Length > MaxFingerprintCharacters - builder.Length)
            {
                throw FingerprintComplexityException(symbol);
            }
            builder.Append(value);
        }

        private static ContractException FingerprintComplexityException(ISymbol symbol) =>
            new("RPC schema fingerprint exceeds the supported complexity limit of " + MaxFingerprintCharacters.ToString("N0", CultureInfo.InvariantCulture) + " characters.", symbol);

        private static void AppendFingerprint(StringBuilder builder, string value, ISymbol symbol)
        {
            if (value.Length > MaxFingerprintCharacters - builder.Length)
            {
                throw FingerprintComplexityException(symbol);
            }
            builder.Append(value);
        }

        private string Fingerprint()
        {
            var builder = new StringBuilder("mauve-rpc-schema-v1\n");
            foreach (Method method in methods)
            {
                AppendFingerprint(builder, method.Symbol.Name.Length.ToString(CultureInfo.InvariantCulture), method.Symbol);
                AppendFingerprint(builder, ":", method.Symbol);
                AppendFingerprint(builder, method.Symbol.Name, method.Symbol);
                AppendFingerprint(builder, "(", method.Symbol);
                for (int i = 0; i < method.Arguments.Count; i++)
                {
                    if (i != 0)
                    {
                        AppendFingerprint(builder, ",", method.Symbol);
                    }
                    AppendFingerprint(builder, Shape(method.Arguments[i]), method.Symbol);
                }
                AppendFingerprint(builder, ")->", method.Symbol);
                AppendFingerprint(builder, method.Progress is null ? "ordinary:" : "progress:", method.Symbol);
                AppendFingerprint(builder, method.Result is null ? "void" : Shape(method.Result), method.Symbol);
                if (method.Progress is not null)
                {
                    AppendFingerprint(builder, ":", method.Symbol);
                    AppendFingerprint(builder, Shape(method.Progress), method.Symbol);
                }
                AppendFingerprint(builder, "\n", method.Symbol);
            }
            return Hash(builder.ToString());
        }

        internal string Emit()
        {
            var output = new StringBuilder();
            string contract = TypeName(symbol);
            output.AppendLine("// <auto-generated/>").AppendLine("#nullable enable")
                .AppendLine("namespace Mauve.Rpc.Generated")
                .AppendLine("{")
                .Append("internal sealed class ").Append(generatedName).Append(" : global::Mauve.Rpc.Bindings.RpcInterfaceDescriptor<").Append(contract).AppendLine(">")
                .AppendLine("{")
                .Append("[global::System.Runtime.CompilerServices.ModuleInitializer] internal static void Register() => global::Mauve.Rpc.Bindings.RpcGenerated.Register<").Append(contract).Append(">(new ").Append(generatedName).AppendLine("());")
                .Append("internal ").Append(generatedName).Append("() : base(").Append(Literal(id)).Append(", ").Append(version.ToString(CultureInfo.InvariantCulture)).Append(", ").Append(Literal(Fingerprint()));
            foreach (Method method in methods)
            {
                output.Append(", ").Append(Literal(method.Symbol.Name));
            }
            output.AppendLine(") { }")
                .Append("public override ").Append(contract).AppendLine(" CreateProxy(global::Mauve.Rpc.RpcSession session, string target, global::Mauve.Rpc.Bindings.RpcBindingOptions options) => new Proxy(session, target, options);")
                .AppendLine("private sealed class Proxy : " + contract)
                .AppendLine("{")
                .AppendLine("private readonly global::Mauve.Rpc.RpcSession session;")
                .AppendLine("private readonly string target;")
                .AppendLine("private readonly global::Mauve.Rpc.Bindings.RpcBindingOptions options;")
                .AppendLine("internal Proxy(global::Mauve.Rpc.RpcSession session, string target, global::Mauve.Rpc.Bindings.RpcBindingOptions options) { this.session = global::Mauve.Rpc.Bindings.RpcGenerated.CaptureSession(session); this.target = target; this.options = options; }");
            foreach (Method method in methods)
            {
                EmitProxy(output, method);
            }
            output.AppendLine("}")
                .Append("public override async global::System.Threading.Tasks.Task DispatchAsync(").Append(contract).AppendLine(" implementation, string method, global::Mauve.Rpc.RpcIncomingRequestFlow flow, global::Mauve.Rpc.Bindings.RpcBindingContext context, global::System.Threading.CancellationToken cancellationToken)")
                .AppendLine("{")
                .AppendLine("switch (method)")
                .AppendLine("{");
            foreach (Method method in methods)
            {
                EmitDispatch(output, method);
            }
            output.AppendLine("default: throw new global::System.InvalidOperationException(\"Unknown RPC method.\");")
                .AppendLine("}")
                .AppendLine("}");
            foreach (WireType type in types.Where(t => t.Kind != "iface"))
            {
                EmitCodec(output, type);
            }
            return output.AppendLine("}").AppendLine("}").ToString();
        }

        private void EmitProxy(StringBuilder output, Method method)
        {
            IMethodSymbol symbol = method.Symbol;
            string writer = "__rpcWriter";
            while (symbol.Parameters.Any(p => p.Name == writer))
            {
                writer += "_";
            }
            output.Append(TypeName(symbol.ReturnType)).Append(' ').Append(TypeName(symbol.ContainingType)).Append('.').Append(Identifier(symbol.Name)).Append('(')
                .Append(string.Join(", ", symbol.Parameters.Select(p => TypeName(p.Type) + " " + Identifier(p.Name)))).AppendLine(")")
                .AppendLine("{");
            if (method.IsValueTask)
            {
                output.Append("return new ").Append(TypeName(symbol.ReturnType)).Append('(');
            }
            else
            {
                output.Append("return ");
            }
            output.Append("global::Mauve.Rpc.Bindings.RpcGenerated.")
                .Append(method.Progress is null ? "InvokeAsync" : "StartAsync")
                .Append("(this.session, this.target + ").Append(Literal("/" + symbol.Name)).Append(", this.options, ").Append(writer).Append(" => { ").Append(writer).Append(".WriteStartArray(")
                .Append(method.Arguments.Count.ToString(CultureInfo.InvariantCulture)).AppendLine(");");
            for (int i = 0; i < method.Arguments.Count; i++)
            {
                output.Append("global::Mauve.Rpc.Generated.").Append(generatedName).Append(".Write").Append(method.Arguments[i].Index).Append('(').Append(writer).Append(", ").Append(Identifier(symbol.Parameters[i].Name)).AppendLine(");");
            }
            output.Append(writer).Append(".WriteEndArray(); }");
            if (method.Result is not null)
            {
                output.Append(", ").Append(ReadExpression(method.Result, symbol));
            }
            if (method.Progress is not null)
            {
                output.Append(", global::Mauve.Rpc.Generated.").Append(generatedName).Append(".Read").Append(method.Progress.Index);
            }
            output.Append(", ").Append(method.HasToken ? Identifier(symbol.Parameters.Last().Name) : "global::System.Threading.CancellationToken.None").Append(')');
            if (method.IsValueTask)
            {
                output.Append(')');
            }
            output.AppendLine(";").AppendLine("}");
        }

        private string ReadExpression(WireType type, IMethodSymbol method)
        {
            if (type.Kind != "iface")
            {
                return "global::Mauve.Rpc.Generated." + generatedName + ".Read" + type.Index.ToString(CultureInfo.InvariantCulture);
            }

            string reader = "__rpcReader";
            while (method.Parameters.Any(p => p.Name == reader))
            {
                reader += "_";
            }
            string name = TypeName(type.Symbol.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
            return reader + " => global::Mauve.Rpc.Bindings.RpcGenerated." + (type.Nullable ? "ReadNullableInterface<" : "ReadInterface<") +
                name + ">(" + reader + ", this.session, this.options)";
        }

        private static void EmitDispatch(StringBuilder output, Method method)
        {
            output.Append("case ").Append(Literal(method.Symbol.Name)).AppendLine(":")
                .AppendLine("{");
            for (int i = 0; i < method.Arguments.Count; i++)
            {
                output.Append(TypeName(method.Arguments[i].Symbol)).Append(" arg").Append(i).AppendLine(" = default!;");
            }
            output.AppendLine("try")
                .AppendLine("{")
                .AppendLine("var reader = context.ReadArguments(flow.Request);")
                .Append("if (reader.ReadStartArray() != ").Append(method.Arguments.Count).AppendLine(") throw new global::System.FormatException(\"Invalid RPC argument count.\");");
            for (int i = 0; i < method.Arguments.Count; i++)
            {
                output.Append("arg").Append(i).Append(" = Read").Append(method.Arguments[i].Index).AppendLine("(reader);");
            }
            output.AppendLine("reader.ReadEndArray();")
                .AppendLine("reader.Complete();")
                .AppendLine("}")
                .AppendLine("catch (global::System.Exception error) when (error is global::System.FormatException || error is global::System.OverflowException || error is global::System.Formats.Cbor.CborContentException || error is global::System.InvalidOperationException)")
                .AppendLine("{ throw new global::Mauve.Rpc.Bindings.RpcArgumentException(\"Invalid RPC arguments.\", error); }");
            if (method.Result is not null)
            {
                output.Append("var result = ");
            }
            output.Append("await implementation.").Append(Identifier(method.Symbol.Name)).Append('(')
                .Append(string.Join(", ", Enumerable.Range(0, method.Arguments.Count).Select(i => "arg" + i.ToString(CultureInfo.InvariantCulture))
                    .Concat(method.HasToken ? new[] { method.Progress is null ? "cancellationToken" : "context.CancellationToken" } : Array.Empty<string>())))
                .AppendLine(").ConfigureAwait(false);");
            if (method.Result is { Kind: "iface" } interfaceResult)
            {
                string flag = interfaceResult.Nullable ? "true" : "false";
                if (method.Progress is not null)
                {
                    string typeArguments = TypeName(interfaceResult.Symbol.WithNullableAnnotation(NullableAnnotation.NotAnnotated)) + ", " + TypeName(method.Progress.Symbol);
                    output.Append("await global::Mauve.Rpc.Bindings.RpcGenerated.").Append(interfaceResult.Nullable ? "RunNullableInterfaceAsync<" : "RunInterfaceAsync<")
                        .Append(typeArguments).Append(">(flow, context, result, Write").Append(method.Progress.Index).AppendLine(", cancellationToken).ConfigureAwait(false);");
                }
                else
                {
                    output.Append("await global::Mauve.Rpc.Bindings.RpcGenerated.RespondInterfaceAsync(flow, context, result, ").Append(flag)
                        .AppendLine(", cancellationToken).ConfigureAwait(false);");
                }
            }
            else if (method.Progress is not null)
            {
                output.Append("await global::Mauve.Rpc.Bindings.RpcGenerated.RunAsync(flow, context, result, Write").Append(method.Result!.Index)
                    .Append(", Write").Append(method.Progress.Index).AppendLine(", cancellationToken).ConfigureAwait(false);");
            }
            else if (method.Result is not null)
            {
                output.Append("await global::Mauve.Rpc.Bindings.RpcGenerated.RespondAsync(flow, context, result, Write").Append(method.Result.Index)
                    .AppendLine(", cancellationToken).ConfigureAwait(false);");
            }
            else
            {
                output.AppendLine("await global::Mauve.Rpc.Bindings.RpcGenerated.RespondVoidAsync(flow, context, cancellationToken).ConfigureAwait(false);");
            }
            output.AppendLine("return;").AppendLine("}");
        }

        private void EmitCodec(StringBuilder output, WireType type)
        {
            string name = TypeName(type.Symbol);
            output.Append("private static void Write").Append(type.Index).Append("(global::Mauve.Rpc.Bindings.RpcCborWriter writer, ").Append(name).AppendLine(" value)")
                .AppendLine("{");
            if (type.Nullable)
            {
                output.AppendLine("if (value is null) { writer.WriteNull(); return; }");
            }
            else if (type.Symbol.IsReferenceType)
            {
                output.AppendLine("if (value is null) throw new global::System.InvalidOperationException(\"A non-null RPC value was null.\");");
            }
            switch (type.Kind)
            {
                case "nullable":
                    output.Append("Write").Append(type.Element!.Index).AppendLine("(writer, value.Value);");
                    break;
                case "bool": output.AppendLine("writer.WriteBoolean(value);"); break;
                case "sbyte": case "short": case "int": output.AppendLine("writer.WriteInt32(value);"); break;
                case "byte": case "ushort": case "char": case "uint": output.AppendLine("writer.WriteUInt32(value);"); break;
                case "long": output.AppendLine("writer.WriteInt64(value);"); break;
                case "ulong": output.AppendLine("writer.WriteUInt64(value);"); break;
                case "float": output.AppendLine("writer.WriteSingle(value);"); break;
                case "double": output.AppendLine("writer.WriteDouble(value);"); break;
                case "string": output.AppendLine("writer.WriteTextString(value);"); break;
                case "bytes": output.AppendLine("writer.WriteByteString(value);"); break;
                case "enum":
                    output.Append("Write").Append(type.Element!.Index).Append("(writer, (").Append(TypeName(type.Element.Symbol)).AppendLine(")value);");
                    break;
                case "array": case "list":
                    output.Append("writer.WriteStartArray(value.").Append(type.Kind == "array" ? "Length" : "Count").AppendLine(");")
                        .Append("foreach (var item in value) Write").Append(type.Element!.Index).AppendLine("(writer, item);")
                        .AppendLine("writer.WriteEndArray();");
                    break;
                case "dto":
                    output.Append("writer.WriteStartMap(").Append(type.Members.Count).AppendLine(");");
                    foreach (Member member in type.Members)
                    {
                        output.Append("writer.WriteInt32(").Append(member.Id).Append("); Write").Append(member.Type.Index).Append("(writer, value.")
                            .Append(Identifier(member.Property.Name)).AppendLine(");");
                    }
                    output.AppendLine("writer.WriteEndMap();");
                    break;
            }
            output.AppendLine("}")
                .Append("private static ").Append(name).Append(" Read").Append(type.Index).AppendLine("(global::Mauve.Rpc.Bindings.RpcCborReader reader)")
                .AppendLine("{");
            if (type.Nullable)
            {
                output.AppendLine("if (reader.TryReadNull()) return null;");
            }
            else if (type.Symbol.IsReferenceType)
            {
                output.AppendLine("if (reader.TryReadNull()) throw new global::System.FormatException(\"A non-null RPC value was null.\");");
            }
            switch (type.Kind)
            {
                case "nullable": output.Append("return Read").Append(type.Element!.Index).AppendLine("(reader);"); break;
                case "bool": output.AppendLine("return reader.ReadBoolean();"); break;
                case "sbyte": case "short": output.Append("return checked((").Append(name).AppendLine(")reader.ReadInt32());"); break;
                case "int": output.AppendLine("return reader.ReadInt32();"); break;
                case "byte": case "ushort": case "char": output.Append("return checked((").Append(name).AppendLine(")reader.ReadUInt32());"); break;
                case "uint": output.AppendLine("return reader.ReadUInt32();"); break;
                case "long": output.AppendLine("return reader.ReadInt64();"); break;
                case "ulong": output.AppendLine("return reader.ReadUInt64();"); break;
                case "float": output.AppendLine("return reader.ReadSingle();"); break;
                case "double": output.AppendLine("return reader.ReadDouble();"); break;
                case "string": output.AppendLine("return reader.ReadTextString();"); break;
                case "bytes": output.AppendLine("return reader.ReadByteString();"); break;
                case "enum": output.Append("return (").Append(name).Append(")Read").Append(type.Element!.Index).AppendLine("(reader);"); break;
                case "array":
                    output.AppendLine("int count = reader.ReadStartArray();")
                        .Append("var values = global::System.GC.AllocateArray<").Append(TypeName(type.Element!.Symbol)).AppendLine(">(count);")
                        .Append("for (int i = 0; i < count; i++) values[i] = Read").Append(type.Element.Index).AppendLine("(reader);")
                        .AppendLine("reader.ReadEndArray();")
                        .AppendLine("return values;");
                    break;
                case "list":
                    output.AppendLine("int count = reader.ReadStartArray();")
                        .Append("var values = new global::System.Collections.Generic.List<").Append(TypeName(type.Element!.Symbol)).AppendLine(">(count);")
                        .Append("for (int i = 0; i < count; i++) values.Add(Read").Append(type.Element.Index).AppendLine("(reader));")
                        .AppendLine("reader.ReadEndArray();")
                        .AppendLine("return values;");
                    break;
                case "dto": EmitDtoRead(output, type); break;
            }
            output.AppendLine("}");
        }

        private void EmitDtoRead(StringBuilder output, WireType type)
        {
            foreach (Member member in type.Members)
            {
                output.Append(TypeName(member.Type.Symbol)).Append(" member").Append(member.Id).AppendLine(" = default!;")
                    .Append("bool seen").Append(member.Id).AppendLine(" = false;");
            }
            output.AppendLine("int count = reader.ReadStartMap();")
                .Append("if (count != ").Append(type.Members.Count).AppendLine(") throw new global::System.FormatException(\"Invalid RPC member count.\");")
                .AppendLine("for (int i = 0; i < count; i++)")
                .AppendLine("{")
                .AppendLine("switch (reader.ReadInt32())")
                .AppendLine("{");
            foreach (Member member in type.Members)
            {
                output.Append("case ").Append(member.Id).Append(": if (seen").Append(member.Id)
                    .AppendLine(") throw new global::System.FormatException(\"Duplicate RPC member.\");")
                    .Append("seen").Append(member.Id).Append(" = true; member").Append(member.Id).Append(" = Read").Append(member.Type.Index).AppendLine("(reader); break;");
            }
            output.AppendLine("default: throw new global::System.FormatException(\"Unknown RPC member.\");")
                .AppendLine("}").AppendLine("}").AppendLine("reader.ReadEndMap();");
            foreach (Member member in type.Members)
            {
                output.Append("if (!seen").Append(member.Id).AppendLine(") throw new global::System.FormatException(\"Missing RPC member.\");");
            }
            string name = TypeName(type.Symbol.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
            if (type.Positional)
            {
                output.Append("return new ").Append(name).Append('(').Append(string.Join(", ", positional[type].Select(m => "member" + m.Id.ToString(CultureInfo.InvariantCulture)))).AppendLine(");");
            }
            else
            {
                output.Append("return new ").Append(name).Append(" { ")
                    .Append(string.Join(", ", type.Members.Select(m => Identifier(m.Property.Name) + " = member" + m.Id.ToString(CultureInfo.InvariantCulture))))
                    .AppendLine(" };");
            }
        }
    }
}
