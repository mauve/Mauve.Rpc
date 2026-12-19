using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Mauve.Rpc.Protocol;

namespace Mauve.Rpc.Bindings;

/// <summary>Shared runtime operations for generated code. No runtime type discovery is performed.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class RpcGenerated
{
    /// <summary>Captures the connection that owns a generated proxy or exported reference.</summary>
    public static RpcSession CaptureSession(RpcSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.CaptureConnection();
    }
    private static class Registration<T> where T : class
    {
        internal static RpcInterfaceDescriptor<T>? Descriptor;
    }

    public static void Register<T>(RpcInterfaceDescriptor<T> descriptor) where T : class
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (Interlocked.CompareExchange(ref Registration<T>.Descriptor, descriptor, null) is not null)
        {
            throw new InvalidOperationException("An RPC descriptor is already registered for this contract.");
        }
    }

    internal static RpcInterfaceDescriptor<T> Descriptor<T>() where T : class
    {
        if (Volatile.Read(ref Registration<T>.Descriptor) is { } registered)
        {
            return registered;
        }

        // The contract assembly's generated registration runs from its module initializer, which can still be pending.
        RuntimeHelpers.RunModuleConstructor(typeof(T).Module.ModuleHandle);
        return Volatile.Read(ref Registration<T>.Descriptor) ??
            throw new InvalidOperationException("No generated RPC binding was registered. Reference the bindings generator in the contract project.");
    }

    public static async Task<TResult> InvokeAsync<TResult>(RpcSession session, string target, RpcBindingOptions options,
        Action<RpcCborWriter> write, Func<RpcCborReader, TResult> read, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int maxBytes = session.Options.MessageLimits.MaxPayloadBytes;
        byte[] arguments = Encode(write, maxBytes);
        Message response = await session.Request(target, options.Authorization, options.TraceParent, options.Headers,
            new ReadOnlyMemory<byte>(arguments), [], cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        RpcCborReader reader = Read(response, maxBytes);
        TResult result = read(reader);
        reader.Complete();
        return result;
    }

    public static async Task InvokeAsync(RpcSession session, string target, RpcBindingOptions options,
        Action<RpcCborWriter> write, CancellationToken cancellationToken)
    {
        await InvokeAsync(session, target, options, write, static reader =>
        {
            reader.ReadNull();
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<RpcCall<TResult, TProgress>> StartAsync<TResult, TProgress>(
        RpcSession session, string target, RpcBindingOptions options, Action<RpcCborWriter> write,
        Func<RpcCborReader, TResult> readResult, Func<RpcCborReader, TProgress> readProgress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int maxBytes = session.Options.MessageLimits.MaxPayloadBytes;
        byte[] arguments = Encode(write, maxBytes);
        var call = new RpcCall<TResult, TProgress>(session.Options.NotificationQueueCapacity);
        RpcRequestFlow flow = await session.StartRequestAsync(target, options.Authorization, options.TraceParent, options.Headers,
            arguments, [], (message, _) =>
            {
                RpcCborReader reader = Read(message, maxBytes);
                TProgress value = readProgress(reader);
                reader.Complete();
                call.Deliver(value);
                return Task.CompletedTask;
            }, cancellationToken: cancellationToken).ConfigureAwait(false);
        call.Attach(flow, readResult, maxBytes);
        return call;
    }

    public static Task RespondAsync<TResult>(RpcIncomingRequestFlow flow, RpcBindingContext context, TResult result,
        Action<RpcCborWriter, TResult> write, CancellationToken cancellationToken)
    {
        byte[] encoded = Encode(writer => write(writer, result), context.MaxBytes);
        return flow.RespondAsync(200, [MessageCodec.Arguments(encoded)], [], context.LifetimeToken);
    }

    public static Task RespondVoidAsync(RpcIncomingRequestFlow flow, RpcBindingContext context, CancellationToken cancellationToken) =>
        flow.RespondAsync(200, [MessageCodec.Arguments(Encode(static writer => writer.WriteNull(), context.MaxBytes))], [], context.LifetimeToken);

    public static Task RunAsync<TResult, TProgress>(RpcIncomingRequestFlow flow, RpcBindingContext context,
        RpcCall<TResult, TProgress> definition, Action<RpcCborWriter, TResult> writeResult,
        Action<RpcCborWriter, TProgress> writeProgress, CancellationToken cancellationToken) =>
        RunCoreAsync(flow, context, definition, writeProgress,
            result => RespondAsync(flow, context, result, writeResult, cancellationToken));

    public static Task RunInterfaceAsync<TResult, TProgress>(RpcIncomingRequestFlow flow, RpcBindingContext context,
        RpcCall<TResult, TProgress> definition, Action<RpcCborWriter, TProgress> writeProgress,
        CancellationToken cancellationToken) where TResult : class =>
        RunCoreAsync(flow, context, definition, writeProgress,
            result => RespondInterfaceAsync(flow, context, result, false, cancellationToken));

    public static Task RunNullableInterfaceAsync<TResult, TProgress>(RpcIncomingRequestFlow flow, RpcBindingContext context,
        RpcCall<TResult?, TProgress> definition, Action<RpcCborWriter, TProgress> writeProgress,
        CancellationToken cancellationToken) where TResult : class =>
        RunCoreAsync(flow, context, definition, writeProgress,
            result => RespondInterfaceAsync(flow, context, result, true, cancellationToken));

    private static async Task RunCoreAsync<TResult, TProgress>(RpcIncomingRequestFlow flow, RpcBindingContext context,
        RpcCall<TResult, TProgress> definition, Action<RpcCborWriter, TProgress> writeProgress,
        Func<TResult, Task> respond)
    {
        var operation = new RpcCallContext<TProgress>((value, token) =>
        {
            token.ThrowIfCancellationRequested();
            byte[] encoded = Encode(writer => writeProgress(writer, value), context.MaxBytes);
            return flow.NotifyAsync(0, [MessageCodec.Arguments(encoded)], [], context.LifetimeToken);
        }, context.CancellationToken);
        try
        {
            TResult result = await definition.ExecuteAsync(operation).ConfigureAwait(false);
            operation.Complete();
            await respond(result).ConfigureAwait(false);
        }
        finally
        {
            operation.Complete();
        }
    }

    /// <summary>Exports an implementation on the session and responds with its typed reference.</summary>
    public static async Task RespondInterfaceAsync<T>(RpcIncomingRequestFlow flow, RpcBindingContext context, T? implementation,
        bool nullable, CancellationToken cancellationToken) where T : class
    {
        if (implementation is null)
        {
            if (!nullable)
            {
                throw new InvalidOperationException("A non-null RPC interface result was null.");
            }

            await flow.RespondAsync(200, [MessageCodec.Arguments(Encode(static writer => writer.WriteNull(), context.MaxBytes))], [],
                context.LifetimeToken).ConfigureAwait(false);
            return;
        }

        RpcInterfaceDescriptor<T> descriptor = Descriptor<T>();
        RpcBindings.Export export = RpcBindings.Reserve(context.Session, descriptor, implementation);
        byte[] encoded;
        try
        {
            encoded = Encode(writer => RpcBindings.WriteReference(writer, descriptor, export.Target), context.MaxBytes);
        }
        catch
        {
            export.Remove();
            throw;
        }

        try
        {
            await flow.RespondAsync(200, [MessageCodec.Arguments(encoded)], [], context.LifetimeToken).ConfigureAwait(false);
        }
        catch
        {
            // Once the final response may have been written, the peer can hold the reference.
            if (!flow.ResponseStarted)
            {
                export.Remove();
            }

            throw;
        }
    }

    public static T ReadInterface<T>(RpcCborReader reader, RpcSession session, RpcBindingOptions options) where T : class =>
        RpcBindings.ReadReference<T>(reader, session, options, false) ??
        throw new FormatException("A non-null RPC interface result was null.");

    public static T? ReadNullableInterface<T>(RpcCborReader reader, RpcSession session, RpcBindingOptions options) where T : class =>
        RpcBindings.ReadReference<T>(reader, session, options, true);

    internal static byte[] Encode(Action<RpcCborWriter> write, int maxBytes)
    {
        var writer = new RpcCborWriter(maxBytes);
        write(writer);
        return writer.Encode();
    }

    internal static RpcCborReader Read(Message message, int maxBytes)
    {
        if (message.Payloads.Count != 1 || message.Payloads[0].Name != "arguments" || message.Payloads[0].ContentType != "cbor")
        {
            throw new FormatException("Typed RPC requires exactly one arguments/cbor payload.");
        }

        ReadOnlySequence<byte> bytes = message.Payloads[0].Content;
        if (bytes.IsEmpty || bytes.Length > maxBytes)
        {
            throw new FormatException("Typed RPC arguments are empty or exceed the payload budget.");
        }

        return new RpcCborReader(bytes.IsSingleSegment ? bytes.First : bytes.ToArray());
    }

    internal static void EnsureSuccess(Message message)
    {
        if (message.StatusCode == 200)
        {
            return;
        }

        if (message.StatusCode is >= 200 and < 300)
        {
            throw new FormatException("Typed RPC requires status 200 for a successful result.");
        }

        throw new RpcRemoteException(message.StatusCode, $"RPC invocation failed (status {message.StatusCode}).");
    }
}
