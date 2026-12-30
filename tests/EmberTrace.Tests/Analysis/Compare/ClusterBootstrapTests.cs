using EmberTrace.Analysis.Compare;

namespace EmberTrace.Tests.Analysis.Compare;

[TestClass]
public class ClusterBootstrapTests
{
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