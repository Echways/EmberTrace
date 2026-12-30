using EmberTrace.Analysis.Stats;

namespace EmberTrace.Tests.Analysis;

[TestClass]
public class DurationHistogramTests
{
    [TestMethod]
    public void PercentileTicks_UsesNearestRankAtFloatingPointBoundaries()
    {
        var ticks = Enumerable.Range(1, 250).Select(static value => (long)value).ToArray();
        var histogram = new DurationHistogram();
        foreach (var tick in ticks)
            histogram.Add(tick);

        for (long rank = 1; rank < ticks.Length; rank++)
        {
            var boundary = rank * 100.0 / ticks.Length;
            AssertRank(Math.BitDecrement(boundary), rank);
            AssertRank(boundary, rank);
            AssertRank(Math.BitIncrement(boundary), rank + 1);
        }

        void AssertRank(double percentile, long expected)
        {
            Assert.AreEqual(expected, histogram.PercentileTicks(percentile), $"Histogram P{percentile:R}");
            Assert.AreEqual(expected, SampleStatistics.PercentileTicks(ticks, percentile), $"Sample P{percentile:R}");
        }
    }

    [TestMethod]
    public void SparseBuckets_PreserveEarlierCountsWhenExpandingInBothDirections()
    {
        var histogram = new DurationHistogram();
        histogram.Add(1025);
        histogram.Add(1024);
        Assert.AreEqual(1025L, histogram.PercentileTicks(50));

        histogram.Add(long.MaxValue);
        histogram.Add(0);
        histogram.Add(1026);
        Assert.AreEqual(0L, histogram.PercentileTicks(20));
        Assert.AreEqual(1027L, histogram.PercentileTicks(80));
        Assert.AreEqual(long.MaxValue, histogram.PercentileTicks(100));
    }

    [TestMethod]
    public void PercentileTicks_P14OfFiftySamples_ReturnsSeven()
    {
        var histogram = new DurationHistogram();
        for (long ticks = 1; ticks <= 50; ticks++)
            histogram.Add(ticks);

        Assert.AreEqual(7L, histogram.PercentileTicks(14));
    }

    [TestMethod]
    public void TwoBuckets_TrackRepeatedExtremaUntilMiddleBucketArrives()
    {
        var histogram = new DurationHistogram();
        foreach (var ticks in new[] { 9, 9, 1, 9, 1 })
            histogram.Add(ticks);

        Assert.AreEqual(1L, histogram.PercentileTicks(40));
        Assert.AreEqual(9L, histogram.PercentileTicks(41));
        histogram.Add(4);
        Assert.AreEqual(4L, histogram.PercentileTicks(50));
        Assert.AreEqual(9L, histogram.PercentileTicks(51));
    }

    [TestMethod]
    public void Empty_ReportsZeroForEverything()
    {
        var histogram = new DurationHistogram();

        Assert.AreEqual(0, histogram.Count);
        Assert.AreEqual(0, histogram.PercentileTicks(50));
        Assert.AreEqual(0, histogram.PercentileTicks(99));
    }

    [TestMethod]
    public void SmallValues_AreExact()
    {
        var histogram = new DurationHistogram();
        for (var i = 0; i < 64; i++)
            histogram.Add(i);

        Assert.AreEqual(64, histogram.Count);
        Assert.AreEqual(0, histogram.MinTicks);
        Assert.AreEqual(63, histogram.MaxTicks);
        Assert.AreEqual(31, histogram.PercentileTicks(50));
        Assert.AreEqual(63, histogram.PercentileTicks(100));
    }

    [TestMethod]
    public void BucketIndices_AreContiguousAcrossMagnitudeBoundaries()
    {
        Assert.AreEqual(511, DurationHistogram.BucketIndexOf(511));
        Assert.AreEqual(512, DurationHistogram.BucketIndexOf(512));
        Assert.AreEqual(767, DurationHistogram.BucketIndexOf(1023));
        Assert.AreEqual(768, DurationHistogram.BucketIndexOf(1024));
    }

    [TestMethod]
    public void BucketIndexOf_LongMaxValue_StaysInRange()
    {
        var index = DurationHistogram.BucketIndexOf(long.MaxValue);

        Assert.AreEqual(14335, index);
        Assert.AreEqual(long.MaxValue, DurationHistogram.UpperBoundOf(index));
    }

    [TestMethod]
    public void UpperBound_IsNeverBelowTheValueItBuckets()
    {
        long value = 1;
        while (value > 0 && value < long.MaxValue / 3)
        {
            var upper = DurationHistogram.UpperBoundOf(DurationHistogram.BucketIndexOf(value));
            Assert.IsGreaterThanOrEqualTo(value, upper);
            value = value * 3 + 1;
        }
    }

    [TestMethod]
    public void LargeValues_StayWithinOneTwoHundredFiftySixth()
    {
        long value = 64;
        while (value < 1L << 40)
        {
            var reported = DurationHistogram.UpperBoundOf(DurationHistogram.BucketIndexOf(value));
            var error = (double)(reported - value) / value;

            Assert.IsLessThan(0.0040, error);
            value = (long)(value * 1.37) + 1;
        }
    }

    [TestMethod]
    [DataRow(50.0)]
    [DataRow(95.0)]
    [DataRow(99.0)]
    public void PercentileTicks_RelativeError_IsBelowHalfPercent(double percentile)
    {
        var random = new Random(42);
        var values = new long[100_000];
        var histogram = new DurationHistogram();
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = random.NextInt64(1_000, 10_000_001);
            histogram.Add(values[i]);
        }

        Array.Sort(values);
        var rank = (int)Math.Ceiling(percentile / 100.0 * values.Length);
        var exact = values[rank - 1];

        var relativeError = Math.Abs(histogram.PercentileTicks(percentile) - exact) / (double)exact;

        Assert.IsLessThanOrEqualTo(0.005, relativeError);
    }

    [TestMethod]
    public void Percentiles_TrackAKnownDistribution()
    {
        var histogram = new DurationHistogram();

        for (var i = 0; i < 99; i++)
            histogram.Add(1000);
        histogram.Add(1_000_000);

        Assert.AreEqual(100, histogram.Count);
        Assert.AreEqual(1000, histogram.MinTicks);
        Assert.AreEqual(1_000_000, histogram.MaxTicks);

        Assert.IsLessThan(1005L, histogram.PercentileTicks(50));
        Assert.IsLessThan(1005L, histogram.PercentileTicks(95));
        Assert.IsLessThan(1005L, histogram.PercentileTicks(99));
        Assert.AreEqual(1_000_000L, histogram.PercentileTicks(100));
    }

    [TestMethod]
    [DataRow(-0.001)]
    [DataRow(100.001)]
    [DataRow(double.NaN)]
    public void Percentile_OutsideZeroToHundred_Throws(double percentile)
    {
        var histogram = new DurationHistogram();
        histogram.Add(10);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => histogram.PercentileTicks(percentile));
    }

    [TestMethod]
    public void Add_NegativeTicks_Throws()
    {
        var histogram = new DurationHistogram();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => histogram.Add(-1));
    }

    [TestMethod]
    public void PercentileMs_ConvertsWithTheHistogramFrequency()
    {
        var histogram = new DurationHistogram(1_000_000);
        for (var i = 0; i < 100; i++)
            histogram.Add(5_000);

        Assert.AreEqual(1_000_000, histogram.TimestampFrequency);
        Assert.AreEqual(histogram.PercentileTicks(95) / 1_000.0, histogram.PercentileMs(95), 1e-9);
    }

    [TestMethod]
    public void PercentileMs_WithoutFrequency_Throws()
    {
        var histogram = new DurationHistogram();
        histogram.Add(5_000);

        Assert.ThrowsExactly<InvalidOperationException>(() => histogram.PercentileMs(50));
    }

    [TestMethod]
    [DataRow(0L)]
    [DataRow(-1L)]
    public void Constructor_RejectsNonPositiveFrequency(long frequency)
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new DurationHistogram(frequency));
    }
}