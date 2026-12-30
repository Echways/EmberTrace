using System.Collections.Concurrent;
using EmberTrace.Internal.Buffering;
using EmberTrace.Metadata;
using EmberTrace.Sessions;
using EmberTrace.Tracing;

namespace EmberTrace.Internal;

internal sealed class ProfilingState
{
    private static long _nextId;

    private readonly ConcurrentDictionary<long, ThreadWriter> _writers = new();
    private int _nextTrackId;

    public ProfilingState(
        SessionOptions options,
        SessionCollector collector,
        ITraceMetadataProvider metadata,
        CategoryFilter? categoryFilter,
        SamplingPolicy sampling,
        long startTs,
        DateTimeOffset startedAtUtc,
        TraceEnvironment? environment = null)
    {
        Options = options;
        Collector = collector;
        Metadata = metadata;
        CategoryFilter = categoryFilter;
        Sampling = sampling;
        StartTs = startTs;
        StartedAtUtc = startedAtUtc;
        Environment = environment;
        collector.WriterRetired = Forget;
    }

    public AsyncScopeContext Context { get; } = new();
    public long Id { get; } = Interlocked.Increment(ref _nextId);
    public SessionOptions Options { get; }
    public TraceEnvironment? Environment { get; }
    public SessionCollector Collector { get; }
    public ITraceMetadataProvider Metadata { get; }
    public CategoryFilter? CategoryFilter { get; }
    public SamplingPolicy Sampling { get; }
    public long StartTs { get; }
    public DateTimeOffset StartedAtUtc { get; }
    public long EndTs { get; set; }

    public IEnumerable<ThreadWriter> Writers => _writers.Values;

    public ThreadWriter GetWriter()
    {
        return _writers.GetOrAdd(
            ThreadIdentity.Current,
            static (key, state) =>
                new ThreadWriter(state.Collector, state.Sampling, Interlocked.Increment(ref state._nextTrackId), key),
            this);
    }

    private void Forget(ThreadWriter writer)
    {
        _writers.TryRemove(new KeyValuePair<long, ThreadWriter>(writer.OwnerKey, writer));
    }
}