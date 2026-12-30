using EmberTrace.Analysis.Compare;

namespace EmberTrace.Tests.Analysis.Compare;

[TestClass]
public class MannWhitneyTests
{
    [TestMethod]
    [DataRow(new[] { 1.1, 2.3, 3.7, 4.2, 5.9, 6.4 }, new[] { 2.8, 4.9, 7.1, 8.3, 9.6, 10.2, 11.5 },
        60.0 / 1716)]
    [DataRow(new[] { 1.0, 2, 2, 3, 3, 3, 4 }, new[] { 2.0, 3, 4, 4, 5, 5, 6, 7 }, 142.0 / 6435)]
    [DataRow(new[] { 10.0, 10.5, 11.0, 10.2 }, new[] { 20.0, 21.0, 19.5, 20.5, 22.0 }, 2.0 / 126)]
    [DataRow(new[] { 0.0, 0, 0 }, new[] { 1.0, 1, 1 }, 2.0 / 20)]
    [DataRow(new[] { 1.0, 1, 1 }, new[] { 2.0, 2, 3, 4 }, 1.0 / 35)]
    public void TwoSidedP_MatchesExhaustiveLabelCounts(double[] x, double[] y, double expected)
    {
        Assert.AreEqual(expected, MannWhitney.TwoSidedP(x, y), 1e-9);
    }

    [TestMethod]
    public void TwoSidedP_TwentyRuns_CountsBothExtremeAssignments()
    {
        var x = Enumerable.Repeat(0.0, 10).ToArray();
        var y = Enumerable.Repeat(1.0, 10).ToArray();

        Assert.AreEqual(2.0 / 184756, MannWhitney.TwoSidedP(x, y));
    }

    [TestMethod]
    public void TwoSidedP_TwentyOneRuns_UsesCorrectedNormalApproximation()
    {
        var x = Enumerable.Repeat(0.0, 10).ToArray();
        var y = Enumerable.Repeat(1.0, 11).ToArray();

        Assert.AreEqual(9.358841955656162e-6, MannWhitney.TwoSidedP(x, y), 1e-14);
    }

    [TestMethod]
    public void TwoSidedP_MatchesPairwiseEnumerationForEverySplit()
    {
        double[] values = [1, 1, 1, 2, 2, 3, 4];
        var splits = new List<(double[] X, double[] Y, int Distance)>();
        for (var mask = 1; mask < (1 << values.Length) - 1; mask++)
        {
            var x = values.Where((_, i) => (mask & (1 << i)) != 0).ToArray();
            var y = values.Where((_, i) => (mask & (1 << i)) == 0).ToArray();
            // Count wins minus losses directly, independently of the rank calculation.
            var distance = Math.Abs(x.Sum(a => y.Sum(b => a.CompareTo(b))));
            splits.Add((x, y, distance));
        }

        foreach (var group in splits.GroupBy(split => split.X.Length))
            foreach (var split in group)
            {
                var extreme = group.Count(other => other.Distance >= split.Distance);
                Assert.AreEqual((double)extreme / group.Count(), MannWhitney.TwoSidedP(split.X, split.Y));
            }
    }

    [TestMethod]
    public void TwoSidedP_IsSymmetricInItsArguments()
    {
        double[] x = [1, 5, 9, 12];
        double[] y = [2, 3, 20, 25, 30];

        Assert.AreEqual(MannWhitney.TwoSidedP(x, y), MannWhitney.TwoSidedP(y, x), 1e-12);
    }

    [TestMethod]
    public void TwoSidedP_AllValuesEqual_IsOne()
    {
        Assert.AreEqual(1.0, MannWhitney.TwoSidedP([5, 5, 5], [5, 5, 5, 5]));
    }

    [TestMethod]
    public void TwoSidedP_EmptySide_IsOne()
    {
        Assert.AreEqual(1.0, MannWhitney.TwoSidedP([], [1, 2, 3]));
    }

    [TestMethod]
    public void TwoSidedP_ExtremeSeparation_StaysInUnitInterval()
    {
        var x = Enumerable.Range(0, 200).Select(i => (double)i).ToArray();
        var y = Enumerable.Range(1000, 200).Select(i => (double)i).ToArray();

        var p = MannWhitney.TwoSidedP(x, y);

        Assert.IsGreaterThanOrEqualTo(0.0, p);
        Assert.IsLessThan(1e-30, p);
    }
}