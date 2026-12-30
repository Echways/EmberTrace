using EmberTrace.Internal;

namespace EmberTrace.Tracing;

public readonly ref struct Scope
{
    private readonly int _id;
    private readonly ProfilingState? _state;

    internal Scope(int id, ProfilingState state)
    {
        _id = id;
        _state = state;
    }

    public void Dispose()
    {
        if (_state is { } state && !state.Collector.IsClosed)
            Profiler.EndScope(_id, state);
    }
}