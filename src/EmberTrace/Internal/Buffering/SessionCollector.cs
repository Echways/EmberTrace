using EmberTrace.Internal.Time;
using EmberTrace.Sessions;

namespace EmberTrace.Internal.Buffering;

internal sealed class SessionCollector
{
    private const int MinQuarantineChunks = 16;

    private readonly HashSet<Chunk> _active = new();
    private readonly LinkedList<Chunk> _chunks = new();
    private readonly Func<long> _clock;
    private readonly Queue<Chunk>? _inactive;
    private readonly PriorityQueue<Chunk, (long Timestamp, long Order)>? _expiring;
    private long _sealOrder;
    private readonly int _maxTotalChunks;
    private readonly long _maxTotalEvents;
    private readonly Action<OverflowInfo>? _onOverflow;
    private readonly OverflowPolicy _policy;

    private readonly ChunkPool _pool;
    private readonly List<Chunk> _quarantine = new();
    private readonly bool _reclaimsDeadWriters;
    private readonly long _retentionTicks;
    private readonly long _sweepIntervalTicks;
    private readonly object _sync = new();
    private readonly ThreadNameRegistry _threadNames = new();
    private readonly List<ThreadWriter> _writers = new();

    private int _closed;
    private long _droppedChunks;
    private long _droppedEvents;
    private long _nextSweepTimestamp;
    private int _overflowed;
    private long _snapshotDiscardedChunks;
    private int _snapshotsInFlight;

    private long _totalEvents;

    public SessionCollector(SessionOptions options, ChunkPool pool, int chunkCapacity, Func<long>? clock = null)
    {
        _pool = pool;
        _clock = clock ?? Timestamp.Now;
        _policy = options.OverflowPolicy;
        _retentionTicks = RetentionTicks(options.MaxRetentionWindow);
        if (_retentionTicks > 0)
            _expiring = new();
        else if (_policy == OverflowPolicy.DropOldest)
            _inactive = new();

        _maxTotalEvents = options.MaxTotalEvents < 0 ? 0 : options.MaxTotalEvents;
        _maxTotalChunks = options.MaxTotalChunks < 0 ? 0 : options.MaxTotalChunks;
        _onOverflow = options.OnOverflow;

        if (_policy == OverflowPolicy.DropOldest && _maxTotalChunks == 0 && _maxTotalEvents > 0)
        {
            var chunks = 1 + (_maxTotalEvents - 1) / chunkCapacity;
            _maxTotalChunks = chunks > int.MaxValue ? int.MaxValue : (int)Math.Max(1, chunks);
        }

        _reclaimsDeadWriters = _retentionTicks > 0 || _maxTotalChunks > 0 || _maxTotalEvents > 0;
        _sweepIntervalTicks =
            _retentionTicks > 0 ? Math.Min(_retentionTicks, Timestamp.Frequency) : Timestamp.Frequency;
    }

    public Action<ThreadWriter>? WriterRetired { get; set; }

    public int WriterCount
    {
        get
        {
            lock (_sync)
            {
                return _writers.Count;
            }
        }
    }

    public void RegisterWriter(ThreadWriter writer)
    {
        lock (_sync)
        {
            if (!IsClosed)
                _writers.Add(writer);
        }
    }

    public bool IsClosed => Volatile.Read(ref _closed) == 1;
    public bool WasOverflow => Volatile.Read(ref _overflowed) == 1;
    public long DroppedEvents => Interlocked.Read(ref _droppedEvents);
    public long DroppedChunks => Interlocked.Read(ref _droppedChunks);
    public long SnapshotDiscardedChunks => Interlocked.Read(ref _snapshotDiscardedChunks);

    public ChunkCapture[] BeginSnapshot()
    {
        SealDeadWriters(false);
        TrimExpired();
        lock (_sync)
        {
            var captures = new ChunkCapture[_chunks.Count];

            var i = 0;
            foreach (var chunk in _chunks)
                captures[i++] = new ChunkCapture(chunk, chunk.Version, Volatile.Read(ref chunk.Count));

            _snapshotsInFlight++;
            return captures;
        }
    }

    public void EndSnapshot()
    {
        Chunk[] pending;

        lock (_sync)
        {
            if (--_snapshotsInFlight != 0 || _quarantine.Count == 0)
                return;

            pending = _quarantine.ToArray();
            _quarantine.Clear();
        }

        foreach (var chunk in pending)
            _pool.Return(chunk);
    }

    public void RecordSnapshotDiscard(int chunks)
    {
        if (chunks > 0)
            Interlocked.Add(ref _snapshotDiscardedChunks, chunks);
    }

    public IReadOnlyList<Chunk> Chunks
    {
        get
        {
            lock (_sync)
            {
                return _chunks.ToArray();
            }
        }
    }

    public IReadOnlyDictionary<int, string> ThreadNames => _threadNames.Snapshot();

    public void Close()
    {
        lock (_sync)
            Volatile.Write(ref _closed, 1);
    }

    public bool TryAcceptEvent()
    {
        if (IsClosed)
            return false;

        if (_maxTotalEvents <= 0)
            return true;

        var after = Interlocked.Increment(ref _totalEvents);
        if (after <= _maxTotalEvents)
            return true;

        switch (_policy)
        {
            case OverflowPolicy.StopSession:
                Reject(OverflowReason.MaxTotalEvents);
                Close();
                return false;
            case OverflowPolicy.DropOldest:
                if (TryDropOldestForEvents())
                    return true;

                return Reject(OverflowReason.MaxTotalEvents);
            default:
                return Reject(OverflowReason.MaxTotalEvents);
        }
    }

    private bool Reject(OverflowReason reason)
    {
        Interlocked.Decrement(ref _totalEvents);
        Interlocked.Increment(ref _droppedEvents);
        MarkOverflow(reason);
        return false;
    }

    public void MarkChunkInactive(Chunk chunk)
    {
        lock (_sync)
        {
            if (!IsClosed && _active.Remove(chunk))
                EnqueueInactive(chunk);
        }
    }

    private void EnqueueInactive(Chunk chunk)
    {
        // Writers can seal in a different order than their last recorded event.
        if (_expiring is not null)
            _expiring.Enqueue(chunk, (LastTimestamp(chunk), _sealOrder++));
        else
            _inactive?.Enqueue(chunk);
    }

    public void RecordDroppedEvent(OverflowReason reason)
    {
        Interlocked.Increment(ref _droppedEvents);
        MarkOverflow(reason);
    }

    public bool HandleRateLimitExceeded()
    {
        Interlocked.Increment(ref _droppedEvents);
        MarkOverflow(OverflowReason.RateLimit);

        if (_policy == OverflowPolicy.StopSession)
            Close();

        return false;
    }

    public void RegisterThreadName(int threadId, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        lock (_sync)
        {
            if (!IsClosed)
                _threadNames.Set(threadId, name);
        }
    }

    public bool TryRentChunk(out Chunk? chunk, int threadId = 0, int trackId = 0, long firstSequence = 0)
    {
        chunk = null;
        if (IsClosed)
            return false;

        SealDeadWriters(false);
        TrimExpired();

        var swept = false;
        while (true)
        {
            lock (_sync)
            {
                if (IsClosed)
                    return false;

                if (_maxTotalChunks == 0 || _chunks.Count < _maxTotalChunks || MakeRoomLocked())
                {
                    chunk = _pool.Rent();
                    chunk.Assign(threadId, trackId, firstSequence);
                    _chunks.AddLast(chunk.Node);
                    _active.Add(chunk);
                    return true;
                }
            }

            if (_policy != OverflowPolicy.DropOldest || swept)
                return false;

            swept = true;
            SealDeadWriters(true);
        }
    }

    private bool MakeRoomLocked()
    {
        if (_policy == OverflowPolicy.StopSession)
        {
            MarkOverflow(OverflowReason.MaxTotalChunks);
            Close();
            return false;
        }

        if (_policy != OverflowPolicy.DropOldest ||
            !TryDropOldestChunkLocked(out var dropped) || dropped is null)
            return false;

        ReleaseEvents(dropped.Count);
        Interlocked.Increment(ref _droppedChunks);
        MarkOverflow(OverflowReason.MaxTotalChunks);
        Recycle(dropped);
        return true;
    }

    private static long RetentionTicks(TimeSpan window)
    {
        if (window <= TimeSpan.Zero)
            return 0;

        var ticks = window.TotalSeconds * Timestamp.Frequency;
        return ticks >= long.MaxValue ? 0 : (long)ticks;
    }

    private static long LastTimestamp(Chunk chunk)
    {
        var count = Volatile.Read(ref chunk.Count);
        return count == 0 ? long.MinValue : chunk.Events[count - 1].Timestamp;
    }

    private bool SealDeadWriters(bool force)
    {
        if (!_reclaimsDeadWriters || IsClosed)
            return false;

        var now = _clock();
        if (!force && now < Volatile.Read(ref _nextSweepTimestamp))
            return false;

        Volatile.Write(ref _nextSweepTimestamp, now + _sweepIntervalTicks);

        List<ThreadWriter>? retired = null;
        var sealedAny = false;

        lock (_sync)
        {
            if (IsClosed)
                return false;

            var kept = 0;

            for (var i = 0; i < _writers.Count; i++)
            {
                var writer = _writers[i];
                if (writer.IsOwnerAlive)
                {
                    _writers[kept++] = writer;
                    continue;
                }

                var chunk = writer.Abandon();
                if (chunk is not null && _active.Remove(chunk))
                {
                    EnqueueInactive(chunk);
                    sealedAny = true;
                }

                retired ??= new List<ThreadWriter>();
                retired.Add(writer);
            }

            _writers.RemoveRange(kept, _writers.Count - kept);
        }

        var handler = WriterRetired;
        if (retired is not null && handler is not null)
            foreach (var writer in retired)
                handler(writer);

        return sealedAny;
    }

    private void TrimExpired()
    {
        if (_expiring is null || IsClosed)
            return;

        var cutoff = _clock() - _retentionTicks;
        List<Chunk>? expired = null;

        lock (_sync)
        {
            while (!IsClosed && _expiring.TryPeek(out var head, out var priority) && priority.Timestamp < cutoff)
            {
                _expiring.Dequeue();
                _chunks.Remove(head.Node);
                ReleaseEvents(head.Count);
                Interlocked.Increment(ref _droppedChunks);

                expired ??= new List<Chunk>();
                expired.Add(head);
            }
        }

        if (expired is null)
            return;

        foreach (var chunk in expired)
            Recycle(chunk);
    }

    private void Recycle(Chunk chunk)
    {
        lock (_sync)
        {
            if (_snapshotsInFlight > 0)
            {
                if (_quarantine.Count < Math.Max(MinQuarantineChunks, _chunks.Count))
                    _quarantine.Add(chunk);

                return;
            }
        }

        _pool.Return(chunk);
    }

    private void ReleaseEvents(long count)
    {
        if (count <= 0)
            return;

        if (_maxTotalEvents > 0)
            Interlocked.Add(ref _totalEvents, -count);

        Interlocked.Add(ref _droppedEvents, count);
    }

    private bool TryDropOldestForEvents()
    {
        if (_policy != OverflowPolicy.DropOldest)
            return false;

        var dropped = DropOldestWhileOverEventLimit();

        if (Interlocked.Read(ref _totalEvents) > _maxTotalEvents && SealDeadWriters(false))
            dropped |= DropOldestWhileOverEventLimit();

        if (dropped)
            MarkOverflow(OverflowReason.MaxTotalEvents);

        // Another writer may already have released enough events for our reservation.
        return Interlocked.Read(ref _totalEvents) <= _maxTotalEvents;
    }

    private bool DropOldestWhileOverEventLimit()
    {
        List<Chunk>? toRecycle = null;

        lock (_sync)
        {
            while (Interlocked.Read(ref _totalEvents) > _maxTotalEvents)
            {
                if (!TryDropOldestChunkLocked(out var dropped) || dropped is null)
                    break;

                ReleaseEvents(dropped.Count);
                Interlocked.Increment(ref _droppedChunks);

                toRecycle ??= new List<Chunk>();
                toRecycle.Add(dropped);
            }
        }

        if (toRecycle is null)
            return false;

        foreach (var chunk in toRecycle)
            Recycle(chunk);

        return true;
    }

    private bool TryDropOldestChunkLocked(out Chunk? dropped)
    {
        dropped = null;
        if (IsClosed)
            return false;

        if (_expiring is not null)
            _expiring.TryDequeue(out dropped, out _);
        else
            _inactive?.TryDequeue(out dropped);

        if (dropped is null)
            return false;

        _chunks.Remove(dropped.Node);
        return true;
    }

    private void MarkOverflow(OverflowReason reason)
    {
        if (Interlocked.Exchange(ref _overflowed, 1) != 0)
            return;

        var handler = _onOverflow;
        if (handler is null)
            return;

        ThreadPool.UnsafeQueueUserWorkItem(
            new OverflowNotification(handler, new OverflowInfo(reason, _policy)),
            false);
    }

    public void Clear()
    {
        lock (_sync)
        {
            if (_snapshotsInFlight != 0)
                throw new InvalidOperationException("Cannot clear during a snapshot.");

            foreach (var writer in _writers)
                writer.Detach();
            _chunks.Clear();
            _nextSweepTimestamp = 0;
            Volatile.Write(ref _closed, 0);
            _inactive?.Clear();
            _expiring?.Clear();
            _sealOrder = 0;
            _active.Clear();
            _writers.Clear();
            _threadNames.Clear();
            Volatile.Write(ref _snapshotDiscardedChunks, 0L);
            Volatile.Write(ref _overflowed, 0);
            Volatile.Write(ref _totalEvents, 0L);
            Volatile.Write(ref _droppedEvents, 0L);
            Volatile.Write(ref _droppedChunks, 0L);
        }
    }

    private sealed class OverflowNotification(Action<OverflowInfo> handler, OverflowInfo info) : IThreadPoolWorkItem
    {
        public void Execute()
        {
            try
            {
                handler(info);
            }
            catch
            {
            }
        }
    }
}