using System.Buffers;
using Dahomey.Cbor;
using Dahomey.Cbor.Serialization;

namespace Mauve.Rpc.Cli.Tests;

/// <summary>JIT-only example adapter; generated contexts in Dahomey 1.28.0 still produce NativeAOT warnings.</summary>
internal sealed class DahomeyArgumentSerializer(CborSerializerContext context, IReadOnlySet<Type> argumentTypes) : IArgumentSerializer
{
    public ReadOnlyMemory<byte> Serialize<T>(T value)
    {
        if (!argumentTypes.Contains(typeof(T)))
        {
            throw new NotSupportedException("The argument type is not declared in the generated CBOR context.");
        }

        var buffer = new ArrayBufferWriter<byte>();
        Cbor.Serialize(value, buffer, context.Options);
        return buffer.WrittenMemory;
    }
}
