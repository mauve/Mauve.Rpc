using System.Formats.Cbor;
using System.Globalization;
using System.Runtime.CompilerServices;
using Mauve.Rpc.Protocol;

namespace Mauve.Rpc.Bindings;

/// <summary>Generated interface discovery and exposure on either connected peer.</summary>
public static class RpcBindings
{
    internal const string QueryTarget = "/builtin/0/queryinterface";

    public static void BindInterface<T>(this RpcSession session, T implementation) where T : class
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(implementation);
        session = session.CaptureConnection();
        RpcInterfaceDescriptor<T> descriptor = RpcGenerated.Descriptor<T>();
        var dispatcher = (Dispatcher)session.GetOrCreateDispatcher(() => new Dispatcher(session));
        dispatcher.Add(new Binding<T>(descriptor, implementation));
    }

    public static Task<T> QueryInterfaceAsync<T>(this RpcSession session, CancellationToken cancellationToken = default)
        where T : class => QueryInterfaceAsync<T>(session, new RpcBindingOptions(), cancellationToken);

    public static async Task<T> QueryInterfaceAsync<T>(this RpcSession session, RpcBindingOptions options,
        CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        session = session.CaptureConnection();
        RpcInterfaceDescriptor<T> descriptor = RpcGenerated.Descriptor<T>();
        RpcBindingOptions snapshot = options.Snapshot();
        byte[] arguments = EncodeQuery(descriptor.Id, descriptor.Version, descriptor.Schema, null,
            session.Options.MessageLimits.MaxPayloadBytes);
        Message response = await session.Request(QueryTarget, snapshot.Authorization, snapshot.TraceParent,
            snapshot.Headers, new ReadOnlyMemory<byte>(arguments), [], cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is 404 or 409 or 501)
        {
            throw new RpcInterfaceNotSupportedException(descriptor.Id, descriptor.Version, response.StatusCode);
        }

        RpcGenerated.EnsureSuccess(response);
        Negotiation negotiated;
        try
        {
            negotiated = DecodeQuery(RpcGenerated.Read(response, session.Options.MessageLimits.MaxPayloadBytes), true);
        }
        catch (Exception error) when (error is CborContentException or InvalidOperationException or ArgumentException or OverflowException)
        {
            throw new FormatException("The peer returned an invalid RPC interface descriptor.", error);
        }
        if (negotiated.Id != descriptor.Id || negotiated.Version != descriptor.Version ||
            !negotiated.Schema.AsSpan().SequenceEqual(descriptor.Schema) || !ValidTarget(negotiated.Target))
        {
            throw new FormatException("The peer returned an incompatible RPC interface descriptor.");
        }

        return descriptor.CreateProxy(session, negotiated.Target!, snapshot);
    }

    internal sealed class Export(Action remove, string target)
    {
        internal string Target { get; } = target;
        internal void Remove() => remove();
    }

    private sealed class ExportLimitException : Exception;

    private static long nextExport;
    private const string ExportPrefix = "/objects/";

    internal static Export Reserve<T>(RpcSession session, RpcInterfaceDescriptor<T> descriptor, T implementation)
        where T : class =>
        ((Dispatcher)session.GetOrCreateDispatcher(() => new Dispatcher(session))).Reserve(descriptor, implementation);

    internal static void WriteReference<T>(RpcCborWriter writer, RpcInterfaceDescriptor<T> descriptor, string target)
        where T : class
    {
        writer.WriteStartMap(4);
        writer.WriteTextString("id"); writer.WriteTextString(descriptor.Id);
        writer.WriteTextString("version"); writer.WriteInt32(descriptor.Version);
        writer.WriteTextString("schema"); writer.WriteByteString(descriptor.Schema);
        writer.WriteTextString("target"); writer.WriteTextString(target);
        writer.WriteEndMap();
    }

    internal static T? ReadReference<T>(RpcCborReader reader, RpcSession session, RpcBindingOptions options, bool nullable)
        where T : class
    {
        if (nullable && reader.TryReadNull())
        {
            return null;
        }

        RpcInterfaceDescriptor<T> descriptor = RpcGenerated.Descriptor<T>();
        Negotiation reference = DecodeQuery(reader, true);
        if (reference.Id != descriptor.Id || reference.Version != descriptor.Version ||
            !reference.Schema.AsSpan().SequenceEqual(descriptor.Schema) || !ValidExportTarget(reference.Target))
        {
            throw new FormatException("The peer returned an incompatible RPC interface reference.");
        }

        return descriptor.CreateProxy(session, reference.Target!, options);
    }

    private static bool ValidExportTarget(string? target) =>
        target is { Length: > 9 and <= 256 } &&
        target.StartsWith(ExportPrefix, StringComparison.Ordinal) &&
        target.AsSpan(ExportPrefix.Length).IndexOfAnyExcept(ExportTokenChars) < 0;

    private static readonly System.Buffers.SearchValues<char> ExportTokenChars =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    internal static void ValidateIdentity(string id, int version)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 128 ||
            id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')) || version <= 0)
        {
            throw new ArgumentException("RPC interface IDs require 1-128 ASCII token characters and a positive version.");
        }
    }

    private static bool ValidTarget(string? target) =>
        target is { Length: > 1 and <= 256 } && target[0] == '/' && target[^1] != '/' &&
        target != "/builtin" &&
        !target.StartsWith("/builtin/", StringComparison.Ordinal) &&
        !target.Contains("//", StringComparison.Ordinal) &&
        target.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '-' or '_');

    private static string BaseTarget(string id, int version) =>
        "/interfaces/" + id + "/" + version.ToString(CultureInfo.InvariantCulture);

    private static byte[] EncodeQuery(string id, int version, byte[] schema, string? target, int maxBytes)
    {
        var writer = new RpcCborWriter(maxBytes);
        writer.WriteStartMap(target is null ? 3 : 4);
        writer.WriteTextString("id"); writer.WriteTextString(id);
        writer.WriteTextString("version"); writer.WriteInt32(version);
        writer.WriteTextString("schema"); writer.WriteByteString(schema);
        if (target is not null)
        {
            writer.WriteTextString("target"); writer.WriteTextString(target);
        }

        writer.WriteEndMap();
        return writer.Encode();
    }

    private static Negotiation DecodeQuery(RpcCborReader reader, bool response)
    {
        int count = response ? 4 : 3;
        if (reader.ReadStartMap() != count)
        {
            throw new FormatException("Invalid RPC interface negotiation fields.");
        }

        string? id = null;
        int? version = null;
        byte[]? schema = null;
        string? target = null;
        for (int i = 0; i < count; i++)
        {
            switch (reader.ReadTextString())
            {
                case "id" when id is null: id = reader.ReadTextString(); break;
                case "version" when version is null: version = reader.ReadInt32(); break;
                case "schema" when schema is null: schema = reader.ReadByteString(); break;
                case "target" when response && target is null: target = reader.ReadTextString(); break;
                default: throw new FormatException("Unknown or duplicate RPC interface negotiation field.");
            }
        }

        reader.ReadEndMap();
        reader.Complete();
        if (id is null || version is null || schema is not { Length: 32 } || (response && target is null))
        {
            throw new FormatException("Incomplete RPC interface negotiation.");
        }

        ValidateIdentity(id, version.Value);
        return new Negotiation(id, version.Value, schema, target);
    }

    private sealed record Negotiation(string Id, int Version, byte[] Schema, string? Target);

    private abstract class Binding(string id, int version, byte[] schema, HashSet<string> methods, string? target = null)
    {
        internal string Id => id;
        internal int Version => version;
        internal byte[] Schema => schema;
        internal string Target { get; } = target ?? BaseTarget(id, version);
        internal bool HasMethod(string method) => methods.Contains(method);
        internal abstract Task DispatchAsync(string method, RpcIncomingRequestFlow flow,
            RpcBindingContext context, CancellationToken cancellationToken);
    }

    private sealed class Binding<T>(RpcInterfaceDescriptor<T> descriptor, T implementation, string? target = null)
        : Binding(descriptor.Id, descriptor.Version, descriptor.Schema, descriptor.Methods, target) where T : class
    {
        internal override Task DispatchAsync(string method, RpcIncomingRequestFlow flow,
            RpcBindingContext context, CancellationToken cancellationToken) =>
            descriptor.DispatchAsync(implementation, method, flow, context, cancellationToken);
    }

    private sealed class Dispatcher(RpcSession session) : IRpcSessionDispatcher
    {
        private readonly Lock sync = new();
        private readonly Dictionary<string, Binding> bindings = new(StringComparer.Ordinal);
        private readonly ConditionalWeakTable<Message, Lazy<RpcBindingContext>> calls = new();
        private readonly HashSet<string> exports = new(StringComparer.Ordinal);
        private bool watching;
        private bool closed;

        internal Export Reserve<T>(RpcInterfaceDescriptor<T> descriptor, T implementation) where T : class
        {
            string target = ExportPrefix + Interlocked.Increment(ref nextExport).ToString(CultureInfo.InvariantCulture);
            lock (sync)
            {
                if (closed)
                {
                    throw new IOException("The RPC session has ended.");
                }

                if (exports.Count >= session.Options.MaxInterfaceExports)
                {
                    throw new ExportLimitException();
                }

                exports.Add(target);
                bindings.Add(target, new Binding<T>(descriptor, implementation, target));
                if (!watching)
                {
                    watching = true;
                    _ = session.Completion.ContinueWith(static (t, state) =>
                    {
                        _ = t.Exception;
                        ((Dispatcher)state!).Close();
                    }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }

            return new Export(() => Release(target), target);
        }

        private void Release(string target)
        {
            lock (sync)
            {
                if (exports.Remove(target))
                {
                    bindings.Remove(target);
                }
            }
        }

        private void Close()
        {
            lock (sync)
            {
                closed = true;
                foreach (string target in exports)
                {
                    bindings.Remove(target);
                }

                exports.Clear();
            }
        }

        internal void Add(Binding binding)
        {
            lock (sync)
            {
                if (!bindings.TryAdd(binding.Target, binding))
                {
                    throw new InvalidOperationException("The RPC interface identity and version are already bound on this session.");
                }
            }
        }

        private Binding? Find(string target, out string method)
        {
            int slash = target.LastIndexOf('/');
            method = slash >= 0 ? target[(slash + 1)..] : "";
            lock (sync)
            {
                return slash >= 0 && bindings.TryGetValue(target[..slash], out Binding? binding) ? binding : null;
            }
        }

        private RpcBindingContext GetContext(Message request, CancellationToken cancellationToken) =>
            calls.GetValue(request, _ => new Lazy<RpcBindingContext>(
                () => new RpcBindingContext(session, cancellationToken))).Value;

        public async Task<bool> TryHandleAsync(RpcIncomingRequestFlow flow, CancellationToken cancellationToken)
        {
            if (flow.Request.Target == QueryTarget)
            {
                await QueryAsync(flow, cancellationToken).ConfigureAwait(false);
                return true;
            }

            Binding? binding = Find(flow.Request.Target, out string method);
            if (binding is null)
            {
                return false;
            }

            if (!binding.HasMethod(method))
            {
                await flow.RespondAsync(404, [], [], cancellationToken).ConfigureAwait(false);
                return true;
            }

            using RpcBindingContext context = GetContext(flow.Request, cancellationToken);
            try
            {
                await binding.DispatchAsync(method, flow, context, context.CancellationToken).ConfigureAwait(false);
            }
            catch (RpcArgumentException)
            {
                await flow.RespondAsync(400, [], [], cancellationToken).ConfigureAwait(false);
            }
            catch (ExportLimitException) when (!flow.ResponseStarted)
            {
                await flow.RespondAsync(503, [], [], cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (context.CancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                await flow.RespondAsync(499, [], [], cancellationToken).ConfigureAwait(false);
            }

            return true;
        }

        public async Task<bool> TryCancelAsync(Message request, Message cancellation, RpcRespondAsync respond,
            CancellationToken cancellationToken)
        {
            Binding? binding = Find(request.Target, out string method);
            if (binding is null || !binding.HasMethod(method))
            {
                return false;
            }

            if (cancellation.Payloads.Count != 1 || cancellation.Payloads[0].Content.Length != 0)
            {
                await respond(400, [], [], cancellationToken).ConfigureAwait(false);
                return true;
            }

            RpcBindingContext context = GetContext(request, cancellationToken);
            bool accepted = context.RequestCancellation();
            await respond(accepted ? (ushort)201 : (ushort)409, [], [], cancellationToken).ConfigureAwait(false);
            return true;
        }

        private async Task QueryAsync(RpcIncomingRequestFlow flow, CancellationToken cancellationToken)
        {
            Negotiation query;
            try
            {
                query = DecodeQuery(RpcGenerated.Read(flow.Request, session.Options.MessageLimits.MaxPayloadBytes), false);
            }
            catch (Exception error) when (error is FormatException or CborContentException or InvalidOperationException or ArgumentException or OverflowException)
            {
                await flow.RespondAsync(400, [], [], cancellationToken).ConfigureAwait(false);
                return;
            }

            Binding? binding;
            lock (sync)
            {
                bindings.TryGetValue(BaseTarget(query.Id, query.Version), out binding);
            }

            if (binding is null)
            {
                await flow.RespondAsync(404, [], [], cancellationToken).ConfigureAwait(false);
            }
            else if (!query.Schema.AsSpan().SequenceEqual(binding.Schema))
            {
                await flow.RespondAsync(409, [], [], cancellationToken).ConfigureAwait(false);
            }
            else
            {
                byte[] encoded = EncodeQuery(binding.Id, binding.Version, binding.Schema, binding.Target,
                    session.Options.MessageLimits.MaxPayloadBytes);
                await flow.RespondAsync(200, [MessageCodec.Arguments(encoded)], [], cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
