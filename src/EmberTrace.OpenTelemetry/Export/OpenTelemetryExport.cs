using System.Diagnostics;
using EmberTrace.Internal.Time;
using EmberTrace.Metadata;
using EmberTrace.Sessions;

namespace EmberTrace.OpenTelemetry;

public sealed class OpenTelemetryExportOptions
{
    public bool IncludeFlowsAsLinks { get; init; } = true;
    public bool IncludeThreadIdTag { get; init; } = true;
    public DateTimeOffset? BaseUtc { get; init; }
}

public static class OpenTelemetryExport
{
    public static IReadOnlyList<Activity> CreateSpans(
        TraceSession session,
        ITraceMetadataProvider? meta = null,
        OpenTelemetryExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        options ??= new OpenTelemetryExportOptions();
        meta ??= session.Metadata;

        var baseUtc = options.BaseUtc
                      ?? session.StartedAtUtc
                      ?? DateTimeOffset.UtcNow - TimeSpan.FromSeconds(session.DurationMs / 1000.0);
        var spans = new List<Activity>((int)Math.Min(4096, session.EventCount / 2));
        var live = options.IncludeFlowsAsLinks ? new Dictionary<int, List<Activity>>() : null;
        var previous = options.IncludeFlowsAsLinks ? new Dictionary<long, ActivityContext>() : null;
        var reader = new ScopeReader(session);

        using var flows = FlowEvents(session, options.IncludeFlowsAsLinks).GetEnumerator();
        var pendingFlow = flows.MoveNext();

        var ambient = Activity.Current;
        try
        {
            foreach (var step in reader.Read())
            {
                var timestamp = step.Kind == ScopeStepKind.Open ? step.StartTimestamp : step.EndTimestamp;

                while (pendingFlow && flows.Current.Timestamp <= timestamp)
                {
                    AddFlowLink(live!, previous!, flows.Current);
                    pendingFlow = flows.MoveNext();
                }

                if (step.Kind == ScopeStepKind.Open)
                {
                    meta.Resolve(step.Id, out var name, out var category);

                    var activity = new Activity(name);
                    activity.SetIdFormat(ActivityIdFormat.W3C);
                    activity.SetStartTime(ToUtc(session, baseUtc, step.StartTimestamp));

                    if (step.ParentTag is Activity parent)
                        activity.SetParentId(parent.TraceId, parent.SpanId, parent.ActivityTraceFlags);

                    Activity.Current = null;
                    activity.Start();

                    activity.SetTag("embertrace.id", step.Id);

                    if (!string.IsNullOrEmpty(category))
                        activity.SetTag("embertrace.category", category);

                    if (options.IncludeThreadIdTag)
                        activity.SetTag("thread.id", step.ThreadId);

                    if (step.IsAsync)
                        activity.SetTag("embertrace.async_scope_id", step.AsyncScopeId);

                    step.Tag = activity;
                    if (live is not null)
                        Track(live, step.TrackId).Add(activity);
                    continue;
                }

                if (step.Tag is not Activity span)
                    continue;

                if (live is not null)
                    Untrack(live, step.TrackId, span);

                span.SetEndTime(ToUtc(session, baseUtc, step.EndTimestamp));
                span.Stop();
                spans.Add(span);
            }
        }
        finally
        {
            Activity.Current = ambient;
        }

        return spans;
    }

    public static void Export(
        TraceSession session,
        Action<Activity> onSpan,
        ITraceMetadataProvider? meta = null,
        OpenTelemetryExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(onSpan);

        var spans = CreateSpans(session, meta, options);
        for (var i = 0; i < spans.Count; i++)
            onSpan(spans[i]);
    }

    private static IEnumerable<TraceEventRecord> FlowEvents(TraceSession session, bool include)
    {
        if (!include)
            yield break;

        foreach (var e in session.EnumerateEventsSorted())
        {
            if (e.IsScope || e.FlowId == 0)
                continue;

            yield return e;
        }
    }

    private static List<Activity> Track(Dictionary<int, List<Activity>> live, int trackId)
    {
        if (!live.TryGetValue(trackId, out var stack))
        {
            stack = new List<Activity>();
            live.Add(trackId, stack);
        }

        return stack;
    }

    private static void Untrack(Dictionary<int, List<Activity>> live, int trackId, Activity activity)
    {
        if (!live.TryGetValue(trackId, out var stack))
            return;

        var index = stack.LastIndexOf(activity);
        if (index >= 0)
            stack.RemoveAt(index);
    }

    private static void AddFlowLink(Dictionary<int, List<Activity>> live,
        Dictionary<long, ActivityContext> previous, TraceEventRecord e)
    {
        if (e.Kind == TraceEventKind.FlowStart)
            previous.Remove(e.FlowId);

        if (live.TryGetValue(e.TrackId, out var stack) && stack.Count != 0)
        {
            var current = stack[^1];
            if (previous.TryGetValue(e.FlowId, out var source) && source != current.Context)
                current.AddLink(new ActivityLink(source));

            if (e.Kind != TraceEventKind.FlowEnd)
                previous[e.FlowId] = current.Context;
        }

        if (e.Kind == TraceEventKind.FlowEnd)
            previous.Remove(e.FlowId);
    }

    private static DateTime ToUtc(TraceSession session, DateTimeOffset baseUtc, long timestamp)
    {
        var delta = timestamp - session.StartTimestamp;
        if (delta <= 0)
            return baseUtc.UtcDateTime;

        return TickConverter.FromSession(session).ToUtc(baseUtc, delta);
    }
}