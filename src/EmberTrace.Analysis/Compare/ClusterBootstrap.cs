namespace EmberTrace.Analysis.Compare;

internal static class ClusterBootstrap
{
    public static (double LowPercent, double HighPercent) RatioInterval(
        IReadOnlyList<IReadOnlyList<double>> roundsA,
        IReadOnlyList<IReadOnlyList<double>> roundsB,
        int iterations,
        int seed,
        double confidenceLevel)
    {
        var random = new Random(seed);
        var ratios = new List<double>(iterations);
        var bufferA = new List<double>();
        var bufferB = new List<double>();

        for (var i = 0; i < iterations; i++)
        {
            Resample(roundsA, random, bufferA);
            Resample(roundsB, random, bufferB);

            var baseline = Median(bufferA);
            // Removing undefined ratios conditions the interval on a positive baseline.
            if (baseline == 0)
                return (double.NaN, double.NaN);

            ratios.Add(ChangePercent(baseline, Median(bufferB)));
        }

        if (ratios.Count == 0)
            return (double.NaN, double.NaN);

        ratios.Sort();
        var tail = TailIndex(ratios.Count, confidenceLevel);
        return (ratios[tail], ratios[ratios.Count - 1 - tail]);
    }

    internal static double ChangePercent(double baseline, double candidate)
    {
        // Subtract before dividing to avoid cancellation near the change threshold.
        var delta = candidate - baseline;
        var scaled = delta * 100;
        return double.IsInfinity(scaled) ? delta / baseline * 100 : scaled / baseline;
    }

    internal static int TailIndex(int count, double confidenceLevel)
    {
        var last = count - 1;
        if (last == 0)
            return 0;

        // Floor the tail position, comparing at the rounded confidence boundary
        // so (1 - 0.8) * 10 / 2 does not discard one fewer observation.
        var candidate = (int)Math.Round((1 - confidenceLevel) * last / 2);
        var boundary = (last - 2.0 * candidate) / last;
        return confidenceLevel > boundary ? candidate - 1 : candidate;
    }

    public static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
            return 0;

        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        if (sorted.Length % 2 == 1)
            return sorted[middle];

        var left = sorted[middle - 1];
        var right = sorted[middle];
        var sum = left + right;
        return double.IsInfinity(sum) ? left / 2 + right / 2 : sum / 2;
    }

    private static void Resample(IReadOnlyList<IReadOnlyList<double>> rounds, Random random, List<double> into)
    {
        into.Clear();
        for (var r = 0; r < rounds.Count; r++)
        {
            var round = rounds[random.Next(rounds.Count)];
            for (var p = 0; p < round.Count; p++)
                into.Add(round[random.Next(round.Count)]);
        }
    }
}