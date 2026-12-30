using EmberTrace.Analysis.Compare;

namespace EmberTrace.Tests.Analysis.Compare;

[TestClass]
public class ClusterBootstrapTests
{
    [TestMethod]
    public void ChangePercent_SevenPercent_IsExact()
    {
        Assert.AreEqual(7.0, ClusterBootstrap.ChangePercent(100, 107));
    }

    [TestMethod]
    public void RatioInterval_LargeFiniteMedians_PreserveRatio()
    {
        var interval = ClusterBootstrap.RatioInterval(
            [[double.MaxValue, double.MaxValue]],
            [[double.MaxValue / 2, double.MaxValue / 2]], 11, 0, 0.8);

        Assert.AreEqual((-50.0, -50.0), interval);
    }

    [TestMethod]
    public void TailIndex_UsesRoundedRationalBoundaryForElevenAtPointEight()
    {
        Assert.AreEqual(1, ClusterBootstrap.TailIndex(11, 0.8));
        Assert.AreEqual(1, ClusterBootstrap.TailIndex(11, Math.BitDecrement(0.8)));
        Assert.AreEqual(0, ClusterBootstrap.TailIndex(11, Math.BitIncrement(0.8)));
    }

    [TestMethod]
    public void TailIndex_ReturnsOneForFortyOneAtPointNineFive()
    {
        Assert.AreEqual(1, ClusterBootstrap.TailIndex(41, 0.95));
    }

    [TestMethod]
    public void TailIndex_ReturnsZeroForSingleton()
    {
        Assert.AreEqual(0, ClusterBootstrap.TailIndex(1, 0.8));
    }

    [TestMethod]
    public void TailIndex_UsesDefaultConfidenceLevel()
    {
        Assert.AreEqual(249, ClusterBootstrap.TailIndex(10000, 0.95));
    }
}