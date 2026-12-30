namespace EmberTrace.Analysis.Stats;

internal static class SampleStatistics
{
    public static long PercentileTicks(ReadOnlySpan<long> sorted, double percentile)
    {
        if (sorted.IsEmpty)
            return 0;

        return sorted[(int)(NearestRank(sorted.Length, percentile) - 1)];
    }

    internal static long NearestRank(long count, double percentile)
    {
        if (percentile >= 100)
            return count;

        // Compare in percentage space so a rounded boundary (e.g. 161/250)
        // and the next representable percentage select different ranks.
        var candidate = (long)Math.Round(percentile * count / 100.0);
        if (percentile > candidate * 100.0 / count)
            candidate++;

        return Math.Clamp(candidate, 1, count);
    }
}