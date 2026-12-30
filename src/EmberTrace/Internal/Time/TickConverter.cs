using EmberTrace.Sessions;

namespace EmberTrace.Internal.Time;

internal readonly struct TickConverter
{
    private readonly long _frequency;

    public TickConverter(long frequency)
    {
        _frequency = frequency;
    }

    public static TickConverter FromSession(TraceSession session)
    {
        return new TickConverter(session.TimestampFrequency);
    }

    public double ToMs(long ticks)
    {
        return ticks * 1000.0 / _frequency;
    }

    public double ToMs(Int128 ticks)
    {
        return (double)ticks * 1000.0 / _frequency;
    }

    public double ToUs(long ticks)
    {
        return ticks * 1_000_000.0 / _frequency;
    }

    public DateTime ToUtc(DateTimeOffset baseUtc, long ticksFromStart)
    {
        // Keep common stopwatch frequencies on the 64-bit path.
        var delta = _frequency switch
        {
            TimeSpan.TicksPerSecond => ticksFromStart,
            1_000_000_000 => ticksFromStart / 100,
            _ => checked((long)((Int128)ticksFromStart * TimeSpan.TicksPerSecond / _frequency))
        };
        return baseUtc.UtcDateTime.AddTicks(delta);
    }
}