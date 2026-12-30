# Flight recorder

[English](README.md) · [Русский](README.ru.md) · [Documentation](../../README.md)

A flight recorder keeps a bounded window of the recent past in memory and lets you dump it
*without stopping the session*. It turns EmberTrace from a benchmark tool into something you
can leave running in a service: when a request times out, a p99 spikes, or an exception
escapes, you dump the last few seconds of the trace and keep recording.

## Turning it on

```csharp
Tracer.Start(new SessionOptions
{
    OverflowPolicy = OverflowPolicy.DropOldest,
    MaxRetentionWindow = TimeSpan.FromSeconds(10),
    MaxTotalChunks = 256
});
```

- `OverflowPolicy.DropOldest` is required. `MaxRetentionWindow` throws `ArgumentException`
  with any other policy, because dropping *new* events is the opposite of a flight recorder.
- `MaxRetentionWindow` bounds the buffer by wall-clock age. `MaxTotalChunks` bounds it by
  memory. Set both: the window is what you want, the chunk cap is what protects the process
  when the event rate spikes.
- The window is enforced when a writer thread rotates to a new chunk, and again when a
  snapshot is taken. A live thread that stops producing events keeps its last partial chunk.
  A thread that has exited does not: its chunk is sealed by a sweep that runs at most once
  per second (or once per window, if the window is shorter) and then expires like any other.
- When all chunks are active, a new writer drops events until a chunk can be reclaimed. Check `DroppedEvents` and size the limit for peak writer concurrency.

## Taking a snapshot

```csharp
var snapshot = Tracer.Snapshot();
var recent = Tracer.Snapshot(TimeSpan.FromSeconds(5));
```

`Snapshot()` copies everything the buffer currently holds. `Snapshot(window)` copies only the
events at or after `now - window`, which is what you want when the buffer holds 60 seconds but
the incident is 5 seconds wide.

The result is an ordinary `TraceSession`. Everything that works on a stopped session works on
it — `Process()`, `TraceText.Write(...)`, `TraceExport.*`, `TraceFormat.Write(...)`:

```csharp
try
{
    await HandleRequestAsync(request, timeout);
}
catch (TimeoutException)
{
    try
    {
        var path = Path.Combine("out", $"trace-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.ember");
        TraceFormat.Write(Tracer.Snapshot(TimeSpan.FromSeconds(10)), path);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine(ex.Message);
    }

    throw;
}
```

## What a snapshot guarantees

- **The session keeps running.** `Tracer.IsRunning` stays `true`, writer threads are never
  paused, and no event is lost because a snapshot was taken.
- **It does not drain the buffer.** Consecutive snapshots can overlap while events remain in the buffer. The buffer is only
  emptied by the retention window and the overflow policy.
- **Events are never torn.** A snapshot copies a consistent cut of every chunk. Chunks that
  would have been recycled while the copy runs are parked and released afterwards.
- **`EndTimestamp` is the cut.** Every event in the snapshot satisfies
  `Timestamp <= EndTimestamp`.
- **`IsSnapshot` is `true`**, and it survives a `TraceFormat` round trip.

## What a snapshot does not guarantee

- **It is not a global instant.** Threads are copied one after another, so the cut is not a
  synchronized barrier across threads. For a trace this is the right trade: correctness of
  each event, not simultaneity of all of them.
- **Scopes open at the cut appear unclosed.** `ScopeReader` synthesizes a close at
  `EndTimestamp` for them, exactly as it does for a session that stopped mid-scope, and marks
  the step `IsSynthetic`. Consumers that skip synthetic steps skip these too: the Chrome Trace
  exporter emits no complete span for a scope that was still open at the cut. Widen nothing —
  this is the same behaviour a session stopped mid-scope has always had.
- **A windowed snapshot can cut a scope's `Begin` away.** The orphan `End` is counted in
  `ScopeReader.UnmatchedEndCount` and dropped. Widen the window if that matters.

## Cost

Each snapshot copies published events and pins the source chunks while copying. `MaxTotalChunks` limits the recording buffer. Budget separately for the pool, pinned chunks and each snapshot copy. Limit concurrent snapshot requests.

`TraceSession.DroppedEvents` and `DroppedChunks` include events retired by the retention
window. Ageing out is not an overflow: it does not set `WasOverflow` and does not fire
`OnOverflow` on its own.

## Full example

See [`samples/EmberTrace.FlightRecorder`](../../../samples/EmberTrace.FlightRecorder).
