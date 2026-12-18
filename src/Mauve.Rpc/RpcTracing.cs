using System.Diagnostics;

namespace Mauve.Rpc;

internal sealed class ActivityScope : IDisposable
{
    private readonly Activity? activity;
    private readonly Activity? previous;
    private readonly ActivityContext? previousPropagationContext;
    private readonly string traceParent;
    private int disposed;

    private ActivityScope(
        Activity? activity,
        Activity? previous,
        ActivityContext? previousPropagationContext,
        string traceParent)
    {
        this.activity = activity;
        this.previous = previous;
        this.previousPropagationContext = previousPropagationContext;
        this.traceParent = traceParent;
    }

    public static ActivityScope StartClient()
    {
        ActivityContext parent = RpcTracing.GetCurrentContext();
        ActivityScope scope = PushWithoutCurrent();
        Activity? activity = StartW3CActivity(
            RpcTracing.ClientOperationName,
            ActivityKind.Client,
            parent);
        if (activity is null)
        {
            // No client span: keep the caller's ambient context so transport spans and nested RPCs stay parented.
            Activity.Current = scope.previous;
            RpcTracing.CurrentPropagationContext = scope.previousPropagationContext;
            return new ActivityScope(null, scope.previous, scope.previousPropagationContext, RpcTracing.GetTraceParent(parent));
        }

        return new ActivityScope(activity, scope.previous, scope.previousPropagationContext, RpcTracing.GetTraceParent(activity));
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
            if (activity is null)
            {
                RpcTracing.CurrentPropagationContext = parent;
            }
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
            : new ActivityScope(activity, scope.previous, scope.previousPropagationContext, "");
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
        RpcTracing.CurrentPropagationContext = previousPropagationContext;
    }

    private static ActivityScope PushWithoutCurrent()
    {
        Activity? previous = Activity.Current;
        ActivityContext? previousPropagationContext = RpcTracing.CurrentPropagationContext;
        Activity.Current = null;
        RpcTracing.CurrentPropagationContext = null;
        return new ActivityScope(null, previous, previousPropagationContext, "");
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
    private static readonly AsyncLocal<ActivityContext?> PropagationContext = new();

    internal const string ClientOperationName = "RPC request";
    internal const string ServerOperationName = "RPC server";

    internal static ActivitySource Source { get; } = new("Mauve.Rpc", "1.0");

    internal static ActivityContext? CurrentPropagationContext
    {
        get => PropagationContext.Value;
        set => PropagationContext.Value = value;
    }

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

    internal static ActivityContext GetCurrentContext()
    {
        ActivityContext activityContext = GetUsableContext(Activity.Current);
        return activityContext.TraceId != default
            ? activityContext
            : CurrentPropagationContext.GetValueOrDefault();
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
