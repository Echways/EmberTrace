using EmberTrace.Internal.Time;
using EmberTrace.Sessions;

namespace EmberTrace.Internal.Runtime;

internal sealed class RuntimeCounterSampler : IRuntimeCounterSink, IDisposable
{
    internal const string ThreadName = "EmberTrace.Runtime";

    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(1);
    private static readonly TimeSpan MaxInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    private readonly RuntimeCounterCollector _collector;
    private readonly TimeSpan _interval;
    private readonly SystemRuntimeMetrics _metrics;
    private readonly ProfilingState _state;
    private readonly ManualResetEventSlim _stop = new(false);

    private Thread? _thread;

    public RuntimeCounterSampler(ProfilingState state, RuntimeCounters enabled, TimeSpan interval)
    {
        _state = state;
        _interval = Clamp(interval);
        _metrics = new SystemRuntimeMetrics((enabled & RuntimeCounters.Exceptions) != 0);
        _collector = new RuntimeCounterCollector(enabled, _metrics);
    }

    public void Counter(int id, long value, long timestamp)
    {
        Write(id, TraceEventKind.Counter, value, timestamp);
    }

    public void Span(int id, long startTimestamp, long endTimestamp)
    {
        Write(id, TraceEventKind.Begin, 0, startTimestamp);
        Write(id, TraceEventKind.End, 0, endTimestamp);
    }

    private void Write(int id, TraceEventKind kind, long value, long timestamp)
    {
        if (!_state.Collector.IsClosed)
            _state.GetWriter().WriteAt(id, kind, 0, value, timestamp);
    }

    public void Start()
    {
        var thread = new Thread(Loop)
        {
            Name = ThreadName,
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        };

        thread.UnsafeStart();
        _thread = thread;
    }

    public bool Stop()
    {
        _stop.Set();

        var thread = _thread;
        _thread = null;
        return thread is null || thread.Join(StopTimeout);
    }

    public void Dispose()
    {
        var stopped = Stop();
        _metrics.Dispose();

        if (stopped)
            _stop.Dispose();
    }

    private static TimeSpan Clamp(TimeSpan interval)
    {
        if (interval < MinInterval) return MinInterval;
        if (interval > MaxInterval) return MaxInterval;
        return interval;
    }

    private void Loop()
    {
        while (!_stop.IsSet)
        {
            try
            {
                _collector.Sample(Timestamp.Now(), this);
            }
            catch (Exception)
            {
            }

            if (_stop.Wait(_interval))
                return;
        }
    }
}