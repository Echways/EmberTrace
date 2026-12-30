using EmberTrace.Tracing;

namespace EmberTrace.Flow;

public sealed class FlowScope : IDisposable
{
    private readonly Profiler _profiler;
    private readonly long _session;
    private int _ended;

    internal FlowScope(int id, long flowId, Profiler profiler, long session)
    {
        Id = id;
        FlowId = flowId;
        _profiler = profiler;
        _session = session;
    }

    public int Id { get; }

    public long FlowId { get; }

    public bool IsValid => FlowId != 0;

    public void Dispose()
    {
        if (!IsValid) return;
        if (Interlocked.Exchange(ref _ended, 1) != 0) return;
        _profiler.FlowEnd(Id, FlowId, _session);
    }

    public void Step()
    {
        if (!IsValid) return;
        if (Volatile.Read(ref _ended) != 0) return;
        _profiler.FlowStep(Id, FlowId, _session);
    }

    public FlowHandle ToHandle()
    {
        if (!IsValid) return new FlowHandle(Id, 0, _profiler, _session);
        if (Interlocked.Exchange(ref _ended, 1) != 0)
            return new FlowHandle(Id, 0, _profiler, _session);
        return new FlowHandle(Id, FlowId, _profiler, _session);
    }
}