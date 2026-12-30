using EmberTrace.Analysis.Model;
using EmberTrace.Analysis.Stats;
using EmberTrace.Internal.Time;
using EmberTrace.Sessions;

namespace EmberTrace.Analysis.Analyzers;

internal static class CallTreeBuilder
{
    public static ProcessedTrace Process(TraceSession session, bool strict, bool groupByThread)
    {
        var conv = TickConverter.FromSession(session);

        var globalRoot = new MutableNode(0);
        var roots = groupByThread ? new Dictionary<int, MutableNode>(8) : null;
        var hotspots = new Dictionary<int, HotAgg>(256);
        var reader = new ScopeReader(session, strict, session.Options.OnMismatchedEnd);

        foreach (var step in reader.Read())
        {
            if (step.Kind == ScopeStepKind.Open)
            {
                var parentNode = step.ParentTag is TreeFrame parent
                    ? parent.Node
                    : roots is null ? globalRoot : GetRoot(roots, step.TrackId);
                var node = parentNode.GetOrAddChild(step.Id);
                node.Count++;
                step.Tag = new TreeFrame(node);
                continue;
            }

            if (step.Tag is not TreeFrame frame || (step.IsSynthetic && !session.IsSnapshot))
                continue;

            var inclusive = step.DurationTicks;
            if (inclusive < 0)
                continue;

            var exclusive = inclusive - frame.ChildTicks;
            if (exclusive < 0)
                exclusive = 0;

            frame.Node.InclusiveTicks += inclusive;
            frame.Node.ExclusiveTicks += exclusive;

            if (step.ParentTag is TreeFrame parentFrame)
                parentFrame.ChildTicks += inclusive;

            if (step.IsSynthetic)
                continue;

            if (!hotspots.TryGetValue(step.Id, out var agg))
            {
                agg = new HotAgg(session.TimestampFrequency);
                hotspots.Add(step.Id, agg);
            }

            agg.Count++;
            agg.InclusiveTicks += inclusive;
            agg.ExclusiveTicks += exclusive;
            agg.Histogram.Add(inclusive);
            agg.Samples.Add(inclusive);
        }

        var threadList = new List<ThreadTrace>();
        if (roots is not null)
        {
            foreach (var track in reader.Tracks)
                GetRoot(roots, track.Key);

            threadList.EnsureCapacity(roots.Count);
            foreach (var kv in roots)
            {
                MergeInto(globalRoot, kv.Value);
                var threadId = reader.Tracks.TryGetValue(kv.Key, out var id) ? id : kv.Key;

                threadList.Add(new ThreadTrace
                {
                    TrackId = kv.Key,
                    ThreadId = threadId,
                    Name = session.ThreadNames.TryGetValue(threadId, out var name) ? name : null,
                    Root = Freeze(kv.Value, conv)
                });
            }

            threadList.Sort((a, b) => a.TrackId.CompareTo(b.TrackId));
        }

        var globalFrozen = Freeze(globalRoot, conv);
        if (!groupByThread)
            threadList.Add(new ThreadTrace { TrackId = 0, ThreadId = 0, Root = globalFrozen });

        var hotList = new List<HotspotRow>(hotspots.Count);
        foreach (var kv in hotspots)
        {
            var id = kv.Key;
            var a = kv.Value;
            hotList.Add(new HotspotRow
            {
                Id = id,
                Count = a.Count,
                InclusiveMs = conv.ToMs(a.InclusiveTicks),
                ExclusiveMs = conv.ToMs(a.ExclusiveTicks),
                Durations = a.Histogram,
                P50Ms = a.Histogram.PercentileMs(50),
                P95Ms = a.Histogram.PercentileMs(95),
                P99Ms = a.Histogram.PercentileMs(99),
                Shape = ShapeOf(a.Samples, conv)
            });
        }

        hotList.Sort((x, y) => y.InclusiveMs.CompareTo(x.InclusiveMs));

        return new ProcessedTrace
        {
            DurationMs = session.DurationMs,
            StartedAtUtc = session.StartedAtUtc,
            TotalEventCount = reader.TotalEventCount,
            ScopeEventCount = reader.ScopeEventCount,
            ThreadsSeen = reader.Tracks.Count,
            UnmatchedBeginCount = reader.UnmatchedBeginCount,
            UnmatchedEndCount = reader.UnmatchedEndCount,
            MismatchedEndCount = reader.MismatchedEndCount,
            DroppedEvents = session.DroppedEvents,
            DroppedChunks = session.DroppedChunks,
            SampledOutEvents = session.SampledOutEvents,
            WasOverflow = session.WasOverflow,
            Metadata = session.Metadata,
            Threads = threadList,
            GlobalRoot = globalFrozen,
            HotspotsByInclusiveDesc = hotList
        };
    }

    private static MutableNode GetRoot(Dictionary<int, MutableNode> roots, int trackId)
    {
        if (!roots.TryGetValue(trackId, out var root))
        {
            root = new MutableNode(0);
            roots.Add(trackId, root);
        }

        return root;
    }

    private static DistributionShape? ShapeOf(SampleBuffer samples, TickConverter conv)
    {
        if (!samples.IsExact)
            return null;

        using var sorted = SortedSamples.From(samples.Span);
        return DistributionShape.FromSortedTicks(sorted.Values, conv);
    }

    private static CallTreeNode Freeze(MutableNode n, TickConverter conv)
    {
        var pending = new Stack<(MutableNode Node, bool Visited)>();
        pending.Push((n, false));
        while (pending.TryPop(out var entry))
        {
            var node = entry.Node;
            if (!entry.Visited && node.Children is { Count: > 0 } descendants)
            {
                pending.Push((node, true));
                foreach (var child in descendants.Values)
                    pending.Push((child, false));
                continue;
            }

            var children = node.Children?.Values.Select(child => child.Frozen!).ToArray() ?? [];
            Array.Sort(children, static (a, b) =>
            {
                var order = b.InclusiveMs.CompareTo(a.InclusiveMs);
                return order != 0 ? order : a.Id.CompareTo(b.Id);
            });
            node.Frozen = new CallTreeNode
            {
                Id = node.Id,
                Count = node.Count,
                InclusiveMs = conv.ToMs(node.InclusiveTicks),
                ExclusiveMs = conv.ToMs(node.ExclusiveTicks),
                Children = children
            };
        }

        return n.Frozen!;
    }

    private static void MergeInto(MutableNode target, MutableNode source)
    {
        var pending = new Stack<(MutableNode Target, MutableNode Source)>();
        pending.Push((target, source));
        while (pending.TryPop(out var pair))
        {
            pair.Target.Count += pair.Source.Count;
            pair.Target.InclusiveTicks += pair.Source.InclusiveTicks;
            pair.Target.ExclusiveTicks += pair.Source.ExclusiveTicks;

            if (pair.Source.Children is not null)
                foreach (var child in pair.Source.Children.Values)
                    pending.Push((pair.Target.GetOrAddChild(child.Id), child));
        }
    }

    private sealed class MutableNode
    {
        public readonly int Id;
        public Dictionary<int, MutableNode>? Children;
        public CallTreeNode? Frozen;
        public long Count;
        public Int128 ExclusiveTicks;
        public Int128 InclusiveTicks;

        public MutableNode(int id)
        {
            Id = id;
        }

        public MutableNode GetOrAddChild(int id)
        {
            var dict = Children ??= new Dictionary<int, MutableNode>();
            if (!dict.TryGetValue(id, out var n))
            {
                n = new MutableNode(id);
                dict.Add(id, n);
            }

            return n;
        }
    }

    private sealed class TreeFrame
    {
        public TreeFrame(MutableNode node)
        {
            Node = node;
        }

        public MutableNode Node { get; }
        public Int128 ChildTicks { get; set; }
    }

    private sealed class HotAgg(long timestampFrequency)
    {
        public readonly DurationHistogram Histogram = new(timestampFrequency);
        public readonly SampleBuffer Samples = new(SampleBuffer.DefaultLimit);
        public long Count;
        public Int128 ExclusiveTicks;
        public Int128 InclusiveTicks;
    }
}