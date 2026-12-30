using EmberTrace.Internal.Buffering;
using EmberTrace.Sessions;

namespace EmberTrace.Tests.Buffering;

[TestClass]
public class SnapshotBuilderTests
{
    [TestMethod]
    public void Copy_DetachesEventsFromTheLiveChunk()
    {
        var chunk = new Chunk(4);
        chunk.TryWrite(new TraceEvent(1, 100, TraceEventKind.Instant, 0, 0));
        chunk.TryWrite(new TraceEvent(2, 200, TraceEventKind.Instant, 0, 0));

        var captures = new[] { new ChunkCapture(chunk, chunk.Version, chunk.Count) };
        var copied = SnapshotBuilder.Copy(captures, 0, out var discarded);

        chunk.Reset();
        chunk.TryWrite(new TraceEvent(99, 300, TraceEventKind.Instant, 0, 0));

        Assert.AreEqual(0, discarded);
        Assert.HasCount(1, copied);
        Assert.AreEqual(2, copied[0].Count);
        Assert.AreEqual(1, copied[0].Events[0].Id);
        Assert.AreEqual(2, copied[0].Events[1].Id);
    }

    [TestMethod]
    public void Copy_SkipsEmptyChunks()
    {
        var empty = new Chunk(4);
        var captures = new[] { new ChunkCapture(empty, empty.Version, 0) };

        var copied = SnapshotBuilder.Copy(captures, 0, out _);

        Assert.IsEmpty(copied);
    }

    [TestMethod]
    public void Copy_HonoursTheCapturedCountNotTheLiveCount()
    {
        var chunk = new Chunk(8);
        for (var i = 0; i < 5; i++)
            chunk.TryWrite(new TraceEvent(i, 100 + i, TraceEventKind.Instant, 0, 0));

        var captures = new[] { new ChunkCapture(chunk, chunk.Version, 3) };

        var copied = SnapshotBuilder.Copy(captures, 0, out _);

        Assert.AreEqual(3, copied[0].Count);
    }

    [TestMethod]
    public void Copy_WithWindow_KeepsOnlyEventsAtOrAfterTheCutoff()
    {
        var chunk = new Chunk(8);
        chunk.TryWrite(new TraceEvent(1, 100, TraceEventKind.Instant, 0, 0));
        chunk.TryWrite(new TraceEvent(2, 200, TraceEventKind.Instant, 0, 0));
        chunk.TryWrite(new TraceEvent(3, 300, TraceEventKind.Instant, 0, 0));

        var captures = new[] { new ChunkCapture(chunk, chunk.Version, chunk.Count) };
        var copied = SnapshotBuilder.Copy(captures, 200, out _);

        Assert.HasCount(1, copied);
        Assert.AreEqual(2, copied[0].Count);
        Assert.AreEqual(2, copied[0].Events[0].Id);
        Assert.AreEqual(3, copied[0].Events[1].Id);
    }

    [TestMethod]
    public void Copy_WithWindow_DropsChunksThatFallEntirelyBeforeTheCutoff()
    {
        var chunk = new Chunk(4);
        chunk.TryWrite(new TraceEvent(1, 100, TraceEventKind.Instant, 0, 0));

        var captures = new[] { new ChunkCapture(chunk, chunk.Version, chunk.Count) };
        var copied = SnapshotBuilder.Copy(captures, 500, out var discarded);

        Assert.IsEmpty(copied);
        Assert.AreEqual(0, discarded);
    }

    [TestMethod]
    public void Copy_DiscardsChunksRecycledUnderneathTheCopy()
    {
        var chunk = new Chunk(4);
        chunk.TryWrite(new TraceEvent(1, 100, TraceEventKind.Instant, 0, 0));

        var captures = new[] { new ChunkCapture(chunk, chunk.Version - 1, chunk.Count) };
        var copied = SnapshotBuilder.Copy(captures, 0, out var discarded);

        Assert.IsEmpty(copied);
        Assert.AreEqual(1, discarded);
    }

    [TestMethod]
    public async Task Copy_UnderConcurrentRotation_NeverDiscardsAChunk()
    {
        var options = new SessionOptions
        {
            ChunkCapacity = 64,
            MaxTotalChunks = 8,
            OverflowPolicy = OverflowPolicy.DropOldest
        };

        var collector = new SessionCollector(options, new ChunkPool(64), 64);
        using var stop = new CancellationTokenSource();
        using var ready = new CountdownEvent(3);

        var writers = Enumerable.Range(0, 3)
            .Select(index => Task.Run(() =>
            {
                var writer = new ThreadWriter(collector, default, index + 1);

                writer.Write(7, TraceEventKind.Instant, 0, 0);
                ready.Signal();

                while (!stop.IsCancellationRequested)
                    writer.Write(7, TraceEventKind.Instant, 0, 0);
            }))
            .ToArray();

        try
        {
            Assert.IsTrue(ready.Wait(TimeSpan.FromSeconds(30)));

            for (var i = 0; i < 200; i++)
            {
                var captures = collector.BeginSnapshot();

                try
                {
                    var copied = SnapshotBuilder.Copy(captures, 0, out var discarded);
                    collector.RecordSnapshotDiscard(discarded);

                    foreach (var chunk in copied)
                        for (var e = 0; e < chunk.Count; e++)
                            Assert.AreEqual(7, chunk.Events[e].Id);
                }
                finally
                {
                    collector.EndSnapshot();
                }
            }
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(writers);
        }

        Assert.AreEqual(0L, collector.SnapshotDiscardedChunks);
    }

    [TestMethod]
    public void TraceEvent_IsHalfACacheLine()
    {
        Assert.AreEqual(32, System.Runtime.CompilerServices.Unsafe.SizeOf<TraceEvent>());
    }

    [TestMethod]
    public void Copy_WithAWindow_KeepsTheThreadTrackAndSequenceOfTheSurvivors()
    {
        var chunk = new Chunk(8);
        chunk.Assign(7, 3, 41);
        for (var i = 0; i < 5; i++)
            chunk.TryWrite(new TraceEvent(i, 100 + i * 100, TraceEventKind.Instant, 0, 0));

        var captures = new[] { new ChunkCapture(chunk, chunk.Version, chunk.Count) };
        var copied = SnapshotBuilder.Copy(captures, 300, out _).Single();

        CollectionAssert.AreEqual(
            new[]
            {
                new TraceEventRecord(2, 7, 300, TraceEventKind.Instant, 0, 0, 43, 3),
                new TraceEventRecord(3, 7, 400, TraceEventKind.Instant, 0, 0, 44, 3),
                new TraceEventRecord(4, 7, 500, TraceEventKind.Instant, 0, 0, 45, 3)
            },
            Enumerable.Range(0, copied.Count).Select(copied.RecordAt).ToArray());
    }

    [TestMethod]
    public void HandOver_KeepsFullChunks_TrimsPartialOnes_DropsEmptyOnes()
    {
        var full = new Chunk(4);
        for (var i = 0; i < 4; i++)
            full.TryWrite(new TraceEvent(1, i, TraceEventKind.Instant, 0, 0));

        var partial = new Chunk(4);
        partial.TryWrite(new TraceEvent(2, 9, TraceEventKind.Instant, 0, 0));

        var owner = new LinkedList<Chunk>();
        owner.AddLast(full.Node);
        owner.AddLast(partial.Node);
        owner.AddLast(new Chunk(4).Node);
        var handedOver = SnapshotBuilder.HandOver(owner.ToArray());
        Assert.IsNull(full.Node.List);

        Assert.HasCount(2, handedOver);
        Assert.AreSame(full, handedOver[0]);
        Assert.AreNotSame(partial, handedOver[1]);
        Assert.HasCount(1, handedOver[1].Events);
        Assert.AreEqual(2, handedOver[1].Events[0].Id);
    }
}