namespace EmberTrace.Tracing;

public readonly ref struct Scope
{
    private readonly int _id;
    private readonly long _session;
    private readonly Profiler? _profiler;

    internal Scope(int id, Profiler? profiler, long session)
    {
        _id = id;
        _profiler = profiler;
        _session = session;
    }

    public void Dispose()
    {
        _profiler?.EndScope(_id, _session);
    }
}