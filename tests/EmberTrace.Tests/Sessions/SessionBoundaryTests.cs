using EmberTrace.Tracing;

namespace EmberTrace.Tests.Sessions;

[TestClass]
public sealed class SessionBoundaryTests
{
    [TestMethod]
    public void HandlesFromPreviousSession_DoNotWriteIntoReplacement()
    {
        using var tracing = new TracingSession();
        tracing.Start();
        var scope = tracing.Scope(1);
        var flow = tracing.Flow(2);
        var handle = flow.ToHandle();
        tracing.Stop();

        tracing.Start();
        scope.Dispose();
        handle.Step();
        handle.End();
        Assert.AreEqual(0L, tracing.Stop().EventCount);
    }

    [TestMethod]
    public async Task AsyncContext_IsLocalToTheRecording()
    {
        using var first = new TracingSession();
        using var second = new TracingSession();
        first.Start();
        second.Start();
        var parent = first.ScopeAsync(1);
        await using (second.ScopeAsync(2)) { }
        first.Stop();
        first.Start();
        await parent.DisposeAsync();

        Assert.AreEqual(0L, first.Stop().EventCount);
        foreach (var item in second.Stop().EnumerateEvents())
            Assert.AreEqual(0L, item.AsyncContextId);
    }

    [TestMethod]
    public void FailedStart_DoesNotPublishSession()
    {
        var profiler = new Profiler(new ThrowOnceClock());
        Assert.ThrowsExactly<InvalidOperationException>(() => profiler.Start());
        Assert.IsFalse(profiler.IsRunning);
        profiler.Start();
        Assert.AreEqual(0L, profiler.Stop().EventCount);
    }

    private sealed class ThrowOnceClock : TimeProvider
    {
        private bool _failed;

        public override DateTimeOffset GetUtcNow()
        {
            if (_failed)
                return DateTimeOffset.UnixEpoch;

            _failed = true;
            throw new InvalidOperationException();
        }
    }
}
