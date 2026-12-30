namespace EmberTrace.Tracing;

internal sealed class AsyncScopeContext
{
    private readonly AsyncLocal<long> _flowed = new();
    private static long _nextId;

    public long Current => _flowed.Value;

    public static long NewId()
    {
        var id = Interlocked.Increment(ref _nextId);
        return id == 0 ? Interlocked.Increment(ref _nextId) : id;
    }

    public void Set(long scopeId) => _flowed.Value = scopeId;
}