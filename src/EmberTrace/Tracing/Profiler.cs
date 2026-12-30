using System.Diagnostics;
using System.Runtime.CompilerServices;
using EmberTrace.Flow;
using EmberTrace.Internal;
using EmberTrace.Internal.Buffering;
using EmberTrace.Internal.Runtime;
using EmberTrace.Internal.Time;
using EmberTrace.Metadata;
using EmberTrace.Sessions;

namespace EmberTrace.Tracing;

internal sealed class Profiler
{
    private static readonly TimeSpan MaxRetentionWindowLimit = TimeSpan.FromDays(1);

    [ThreadStatic] private static ThreadWriter? _cachedWriter;
    private readonly TimeProvider _clock;
    private readonly IEnvironmentReader _environmentReader;
    private readonly TraceMetadataRegistry _registry;
    private readonly object _lifetime = new();
    private bool _starting;
    private ITraceMetadataProvider? _metadata;
    private long _nextFlowId;
    private RuntimeCounterSampler? _runtimeSampler;
    private volatile ProfilingState? _state;

    public Profiler(
        TimeProvider? clock = null,
        TraceMetadataRegistry? registry = null,
        IEnvironmentReader? environmentReader = null)
    {
        _environmentReader = environmentReader ?? SystemEnvironmentReader.Instance;
        _clock = clock ?? TimeProvider.System;
        _registry = registry ?? TraceMetadataRegistry.Shared;
    }

    public bool IsRunning => _state is not null;
    internal long SessionId => _state?.Id ?? 0;
    internal ProfilingState? State => _state;

    public ITraceMetadataProvider Metadata => _metadata ?? _registry.CreateProvider();

    public long Start(SessionOptions? options = null)
    {
        lock (_lifetime)
        {
            if (_starting || IsRunning)
                throw new InvalidOperationException("Profiler session already running.");

            _starting = true;
            try
            {
                return StartCore(options);
            }
            finally
            {
                _starting = false;
            }
        }
    }

    private long StartCore(SessionOptions? options)
    {
        var opts = options ?? new SessionOptions();
        ValidateRetention(opts);

        var chunkCapacity = Math.Max(1024, opts.ChunkCapacity);
        var collector = new SessionCollector(opts, new ChunkPool(chunkCapacity, ChunkPool.DefaultMaxRetained),
            chunkCapacity);

        var meta = _registry.CreateProvider();
        if (opts.EnableRuntimeMetadata)
            meta = TraceMetadata.Combine(meta, Tracer.Names);

        if (opts.RuntimeCounters != RuntimeCounters.None)
            meta = TraceMetadata.Combine(meta, RuntimeCounterMetadata.Instance);

        CategoryFilter? categoryFilter = null;
        if ((opts.EnabledCategoryIds?.Length ?? 0) > 0 || (opts.DisabledCategoryIds?.Length ?? 0) > 0)
            categoryFilter = new CategoryFilter(meta, opts.EnabledCategoryIds, opts.DisabledCategoryIds);

        var sampling = new SamplingPolicy(opts.SampleEveryNGlobal, opts.SampleEveryNById, opts.MaxEventsPerSecond);

        var environment = CaptureEnvironment(opts);

        var state = new ProfilingState(opts, collector, meta, categoryFilter, sampling, Timestamp.Now(),
            _clock.GetUtcNow(), environment);

        if (opts.RuntimeCounters != RuntimeCounters.None)
        {
            var sampler = new RuntimeCounterSampler(this, opts.RuntimeCounters, opts.RuntimeCounterInterval);
            try
            {
                sampler.Start();
                _runtimeSampler = sampler;
            }
            catch
            {
                sampler.Dispose();
                throw;
            }
        }

        _metadata = meta;
        _state = state;
        return state.Id;
    }

    public TraceSession Stop() =>
        TryStop(null) ?? throw new InvalidOperationException("Profiler session is not running.");

    internal TraceSession? TryStop(long? expectedId)
    {
        lock (_lifetime)
        {
            var state = _state;
            if (state is null || (expectedId.HasValue && state.Id != expectedId))
                return null;

            _state = null;
            return StopCore(state);
        }
    }

    private TraceSession StopCore(ProfilingState state)
    {
        var sampler = _runtimeSampler;
        _runtimeSampler = null;
        sampler?.Dispose();

        state.EndTs = Timestamp.Now();

        var collector = state.Collector;
        collector.Close();

        var chunks = SnapshotBuilder.HandOver(collector.Chunks);

        foreach (var writer in state.Writers)
            writer.Detach();

        return new TraceSession(
            chunks,
            state.StartTs,
            state.EndTs,
            state.Options,
            collector.ThreadNames,
            collector.DroppedEvents,
            collector.DroppedChunks,
            collector.SampledOutEvents,
            collector.WasOverflow,
            state.Metadata,
            0,
            false,
            state.StartedAtUtc,
            state.Environment,
            CaptureEnvironment(state.Options));
    }

    public TraceSession Snapshot(TimeSpan window, long? expectedId = null)
    {
        if (window < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(window), window, "The snapshot window cannot be negative.");

        var state = _state;
        if (state is null || (expectedId.HasValue && state.Id != expectedId))
            return EmptySession(true);

        var collector = state.Collector;
        var captures = collector.BeginSnapshot();

        try
        {
            var cut = Timestamp.Now();
            var cutUtc = _clock.GetUtcNow();
            var min = WindowStart(cut, window);
            var chunks = SnapshotBuilder.Copy(captures, min, out var discarded);
            collector.RecordSnapshotDiscard(discarded);

            var start = min > 0 ? Math.Max(state.StartTs, min) : state.StartTs;

            return new TraceSession(
                chunks,
                start,
                cut,
                state.Options,
                collector.ThreadNames,
                collector.DroppedEvents,
                collector.DroppedChunks,
                collector.SampledOutEvents,
                collector.WasOverflow,
                state.Metadata,
                0,
                true,
                cutUtc - Stopwatch.GetElapsedTime(start, cut),
                state.Environment);
        }
        finally
        {
            collector.EndSnapshot();
        }
    }

    private TraceEnvironment? CaptureEnvironment(SessionOptions options)
    {
        if (!options.CaptureEnvironment)
            return null;

        try
        {
            return EnvironmentProbe.Capture(_environmentReader, options.Tags);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void ValidateRetention(SessionOptions options)
    {
        if (options.MaxRetentionWindow <= TimeSpan.Zero)
            return;

        if (options.MaxRetentionWindow > MaxRetentionWindowLimit)
            throw new ArgumentOutOfRangeException(
                nameof(SessionOptions.MaxRetentionWindow),
                options.MaxRetentionWindow,
                "MaxRetentionWindow must not exceed one day.");

        if (options.OverflowPolicy != OverflowPolicy.DropOldest)
            throw new ArgumentException(
                "MaxRetentionWindow requires OverflowPolicy.DropOldest.",
                nameof(options));
    }

    private static long WindowStart(long cut, TimeSpan window)
    {
        if (window <= TimeSpan.Zero)
            return 0;

        var seconds = window.TotalSeconds;
        if (seconds >= long.MaxValue / (double)Timestamp.Frequency)
            return 0;

        var min = cut - (long)(seconds * Timestamp.Frequency);
        return min > 0 ? min : 0;
    }

    private TraceSession EmptySession(bool isSnapshot)
    {
        return new TraceSession(
            Array.Empty<Chunk>(),
            0,
            0,
            new SessionOptions(),
            new Dictionary<int, string>(),
            0,
            0,
            0,
            false,
            Metadata,
            0,
            isSnapshot);
    }

    public Scope Scope(int id)
    {
        var session = SessionId;
        if (session == 0)
            return default;

        Write(id, TraceEventKind.Begin, 0, 0, session);
        return new Scope(id, this, session);
    }

    internal void EndScope(int id, long session) =>
        Write(id, TraceEventKind.End, 0, 0, session);

    internal void BeginAsyncScope(int id, long scopeId, long parentScopeId, long session) =>
        Write(id, TraceEventKind.Begin, scopeId, parentScopeId, session);

    internal void EndAsyncScope(int id, long scopeId, long parentScopeId, long session) =>
        Write(id, TraceEventKind.End, scopeId, parentScopeId, session);

    public long NewFlowId()
    {
        var x = Interlocked.Increment(ref _nextFlowId);
        return x == 0 ? Interlocked.Increment(ref _nextFlowId) : x;
    }

    public void FlowStart(int id, long flowId)
    {
        if (!IsRunning) return;
        if (flowId == 0) return;
        Write(id, TraceEventKind.FlowStart, flowId, 0);
    }

    public void FlowStep(int id, long flowId, long session = 0)
    {
        if (!IsRunning) return;
        if (flowId == 0) return;
        Write(id, TraceEventKind.FlowStep, flowId, 0, session);
    }

    public void FlowEnd(int id, long flowId, long session = 0)
    {
        if (!IsRunning) return;
        if (flowId == 0) return;
        Write(id, TraceEventKind.FlowEnd, flowId, 0, session);
    }

    public long FlowStartNew(int id)
    {
        var flowId = NewFlowId();
        FlowStart(id, flowId);
        return flowId;
    }

    public long FlowFromActivityCurrent(int id)
    {
        if (!IsRunning || !ActivityBridge.ActivityBridge.TryGetCurrentFlowId(out var flowId))
            return 0;

        FlowStart(id, flowId);
        FlowStep(id, flowId);
        FlowEnd(id, flowId);
        return flowId;
    }

    public void Instant(int id)
    {
        if (!IsRunning) return;
        Write(id, TraceEventKind.Instant, 0, 0);
    }

    public void Counter(int id, long value)
    {
        if (!IsRunning) return;
        Write(id, TraceEventKind.Counter, 0, value);
    }

    public FlowScope Flow(int id)
    {
        var session = SessionId;
        var flowId = session == 0 ? 0 : NewFlowId();
        if (session != 0)
            Write(id, TraceEventKind.FlowStart, flowId, 0, session);
        return new FlowScope(id, flowId, this, session);
    }

    public FlowHandle FlowStartNewHandle(int id)
    {
        var session = SessionId;
        var flowId = session == 0 ? 0 : NewFlowId();
        if (session != 0)
            Write(id, TraceEventKind.FlowStart, flowId, 0, session);
        return new FlowHandle(id, flowId, this, session);
    }

    private void Write(int id, TraceEventKind kind, long flowId, long value, long session = 0)
    {
        var state = _state;
        if (state is null || (session != 0 && state.Id != session))
            return;

        var filter = state.CategoryFilter;
        if (filter is not null && !filter.Allows(id))
            return;

        var writer = _cachedWriter;
        if (writer is null || !writer.BelongsTo(state.Collector))
            writer = AcquireWriter(state);

        if (flowId == 0 && kind is TraceEventKind.Begin or TraceEventKind.End)
            value = state.Context.Current;
        writer.Write(id, kind, flowId, value);
    }

    internal void WriteRuntime(int id, TraceEventKind kind, long value, long timestamp)
    {
        var state = _state;
        if (state is null || state.Collector.IsClosed)
            return;

        state.GetWriter().WriteAt(id, kind, 0, value, timestamp);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ThreadWriter AcquireWriter(ProfilingState state)
    {
        var writer = state.GetWriter();
        _cachedWriter = writer;
        return writer;
    }
}