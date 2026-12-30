namespace EmberTrace.Tracing;

internal sealed class AsyncScopeContext
{
    private sealed record Frame(long Id);

    private readonly AsyncLocal<Frame?> _flowed = new();
    private static long _nextId;

    public long Current => _flowed.Value?.Id ?? 0;

    public static long NewId()
    {
        var id = Interlocked.Increment(ref _nextId);
        return id == 0 ? Interlocked.Increment(ref _nextId) : id;
    }

    public void Set(long scopeId) => _flowed.Value = scopeId == 0 ? null : new Frame(scopeId);
}