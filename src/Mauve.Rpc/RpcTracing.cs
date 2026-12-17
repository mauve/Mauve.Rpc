using System.Diagnostics;

namespace Mauve.Rpc;

internal sealed class ActivityScope : IDisposable
{
    private readonly Activity? activity;
    private readonly Activity? previous;
    private readonly string traceParent;
    private int disposed;

    private ActivityScope(Activity? activity, Activity? previous, string traceParent)
    {
        this.activity = activity;
        this.previous = previous;
        this.traceParent = traceParent;
    }

    public static ActivityScope StartClient()
    {
        Activity? ambient = Activity.Current;
        ActivityContext parent = RpcTracing.GetUsableContext(ambient);
        ActivityScope scope = PushWithoutCurrent();
        Activity? activity = StartW3CActivity(
            RpcTracing.ClientOperationName,
            ActivityKind.Client,
            parent);
        return activity is null
            ? new ActivityScope(null, scope.previous, RpcTracing.GetTraceParent(parent))
            : new ActivityScope(activity, scope.previous, RpcTracing.GetTraceParent(activity));
    }

    public static ActivityScope StartServer(string traceParent)
    {
        ActivityScope scope = PushWithoutCurrent();
        ActivityContext parent = RpcTracing.ParseTraceParent(traceParent);
        Activity? activity;
        if (parent.TraceId != default)
        {
            activity = StartW3CActivity(
                RpcTracing.ServerOperationName,
                ActivityKind.Server,
                parent);
            activity ??= StartPropagationOnly(parent);
        }
        else
        {
            activity = StartW3CActivity(
                RpcTracing.ServerOperationName,
                ActivityKind.Server,
                default);
        }

        return activity is null
            ? scope
            : new ActivityScope(activity, scope.previous, "");
    }

    public string TraceParent => traceParent;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        activity?.Dispose();
        Activity.Current = previous;
    }

    private static ActivityScope PushWithoutCurrent()
    {
        Activity? previous = Activity.Current;
        Activity.Current = null;
        return new ActivityScope(null, previous, "");
    }

    private static Activity? StartPropagationOnly(ActivityContext parent)
    {
        return new Activity(RpcTracing.ServerOperationName)
            .SetIdFormat(ActivityIdFormat.W3C)
            .SetParentId(parent.TraceId, parent.SpanId, parent.TraceFlags)
            .Start();
    }

    private static Activity? StartW3CActivity(
        string operationName,
        ActivityKind kind,
        ActivityContext parent)
    {
        return RpcTracing.Source.CreateActivity(
            operationName,
            kind,
            parent,
            tags: null,
            links: null,
            idFormat: ActivityIdFormat.W3C)?.Start();
    }
}

internal static class RpcTracing
{
    internal const string ClientOperationName = "RPC request";
    internal const string ServerOperationName = "RPC server";

    internal static ActivitySource Source { get; } = new("Mauve.Rpc", "1.0");

    internal static ActivityContext ParseTraceParent(string traceParent)
    {
        if (traceParent.Length != 55 ||
            traceParent[0] != '0' ||
            traceParent[1] != '0' ||
            traceParent[2] != '-' ||
            traceParent[35] != '-' ||
            traceParent[52] != '-')
        {
            return default;
        }

        if (!ActivityContext.TryParse(traceParent, null, out ActivityContext context))
        {
            return default;
        }

        if (context.TraceId == default || context.SpanId == default)
        {
            return default;
        }

        return new ActivityContext(
            context.TraceId,
            context.SpanId,
            context.TraceFlags,
            null,
            isRemote: true);
    }

    internal static ActivityContext GetUsableContext(Activity? activity)
    {
        if (activity is null ||
            activity.IdFormat != ActivityIdFormat.W3C ||
            activity.TraceId == default ||
            activity.SpanId == default)
        {
            return default;
        }

        return activity.Context;
    }

    internal static string GetTraceParent(Activity? activity)
    {
        if (activity is null ||
            activity.IdFormat != ActivityIdFormat.W3C ||
            activity.TraceId == default ||
            activity.SpanId == default)
        {
            return "";
        }

        return FormatTraceParent(activity.Context);
    }

    internal static string GetTraceParent(ActivityContext context)
    {
        return context.TraceId == default || context.SpanId == default
            ? ""
            : FormatTraceParent(context);
    }

    private static string FormatTraceParent(ActivityContext context)
    {
        char sampled = (context.TraceFlags & ActivityTraceFlags.Recorded) != 0 ? '1' : '0';
        return $"00-{context.TraceId}-{context.SpanId}-0{sampled}";
    }
}
