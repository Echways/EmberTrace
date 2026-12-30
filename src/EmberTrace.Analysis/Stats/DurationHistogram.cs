using System.Numerics;
using EmberTrace.Internal.Time;

namespace EmberTrace.Analysis.Stats;

public sealed class DurationHistogram
{
    private const int ExplicitBits = 8;
    private const int SubBucketCount = 1 << (ExplicitBits + 1);
    private const int BucketsPerMagnitude = 1 << ExplicitBits;
    private const int MinMagnitude = ExplicitBits + 1;
    private const int MaxMagnitude = 62;

    internal const int BucketCount = SubBucketCount + (MaxMagnitude - MinMagnitude + 1) * BucketsPerMagnitude;

    private const int PageSize = 128;
    private long[]?[]? _pages;
    private long _minBucketCount;

    public DurationHistogram()
    {
    }

    public DurationHistogram(long timestampFrequency)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timestampFrequency);
        TimestampFrequency = timestampFrequency;
    }

    public long TimestampFrequency { get; }

    public long Count { get; private set; }
    public long MinTicks { get; private set; }
    public long MaxTicks { get; private set; }

    public void Add(long ticks)
    {
        if (ticks < 0)
            throw new ArgumentOutOfRangeException(nameof(ticks), ticks, "Duration ticks must not be negative.");

        var index = BucketIndexOf(ticks);
        if (_pages is not null)
            Increment(index, 1);
        else
            AddToExtrema(index);

        if (Count == 0 || ticks < MinTicks) MinTicks = ticks;
        if (Count == 0 || ticks > MaxTicks) MaxTicks = ticks;

        Count++;
    }

    // Two occupied buckets are fully described by the extrema and one count.
    private void AddToExtrema(int index)
    {
        if (Count == 0)
        {
            _minBucketCount = 1;
            return;
        }

        var first = BucketIndexOf(MinTicks);
        if (index == first)
            _minBucketCount++;
        else if (_minBucketCount == Count)
            _minBucketCount = index < first ? 1 : Count;
        else
        {
            var last = BucketIndexOf(MaxTicks);
            if (index == last)
                return;

            _pages = new long[BucketCount / PageSize][];
            Increment(first, _minBucketCount);
            Increment(last, Count - _minBucketCount);
            Increment(index, 1);
        }
    }

    public long PercentileTicks(double percentile)
    {
        if (percentile is < 0 or > 100 || double.IsNaN(percentile))
            throw new ArgumentOutOfRangeException(nameof(percentile), percentile, "Percentile must be in [0, 100].");

        if (Count == 0)
            return 0;

        var rank = (long)Math.Ceiling(percentile * Count / 100.0);
        if (rank < 1)
            rank = 1;

        if (_pages is null)
            return rank <= _minBucketCount ? Math.Min(UpperBoundOf(BucketIndexOf(MinTicks)), MaxTicks) : MaxTicks;

        long seen = 0;
        for (var pageIndex = 0; pageIndex < _pages.Length; pageIndex++)
        {
            var page = _pages[pageIndex];
            if (page is null)
                continue;

            for (var i = 0; i < page.Length; i++)
            {
                seen += page[i];
                if (seen >= rank)
                    return Math.Min(UpperBoundOf(pageIndex * PageSize + i), MaxTicks);
            }
        }

        return MaxTicks;
    }

    public double PercentileMs(double percentile)
    {
        if (TimestampFrequency == 0)
            throw new InvalidOperationException(
                "The histogram has no timestamp frequency; create it with DurationHistogram(long) or produce it with Analyze().");

        return new TickConverter(TimestampFrequency).ToMs(PercentileTicks(percentile));
    }

    internal static int BucketIndexOf(long value)
    {
        if (value < SubBucketCount)
            return (int)value;

        var magnitude = 63 - BitOperations.LeadingZeroCount((ulong)value);
        var shift = magnitude - ExplicitBits;
        var sub = (int)((value >> shift) & (BucketsPerMagnitude - 1));

        return SubBucketCount + (magnitude - MinMagnitude) * BucketsPerMagnitude + sub;
    }

    internal static long UpperBoundOf(int index)
    {
        if (index < SubBucketCount)
            return index;

        var offset = index - SubBucketCount;
        var magnitude = MinMagnitude + offset / BucketsPerMagnitude;
        var sub = offset % BucketsPerMagnitude;
        var shift = magnitude - ExplicitBits;

        var lower = (long)(BucketsPerMagnitude + sub) << shift;
        return lower + (1L << shift) - 1;
    }

    private void Increment(int index, long count)
    {
        var page = _pages![index / PageSize] ??= new long[PageSize];
        page[index % PageSize] += count;
    }
}