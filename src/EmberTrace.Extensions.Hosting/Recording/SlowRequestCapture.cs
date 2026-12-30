using System.Diagnostics;
using EmberTrace.Extensions.Hosting.Configuration;
using EmberTrace.Sessions;
using Microsoft.Extensions.Logging;

namespace EmberTrace.Extensions.Hosting.Recording;

internal sealed class SlowRequestCapture(ILogger<SlowRequestCapture> logger, TimeProvider time)
{
    private readonly object _gate = new();
    private bool _draining;
    private long _nextAllowedUtcTicks = long.MinValue;
    private Task _pending = Task.CompletedTask;

    public Task? TryCapture(EmberTraceOptions options, string request, long startTimestamp, TimeSpan elapsed,
        long? expectedSession = null)
    {
        var sessionId = expectedSession ?? Tracer.Default.SessionId;
        var slow = options.SlowRequests;

        if (!slow.Enabled || sessionId == 0 || Tracer.Default.SessionId != sessionId)
            return null;

        lock (_gate)
        {
            if (_draining || !_pending.IsCompleted)
                return null;

            try
            {
                var now = time.GetUtcNow();
                if (now.UtcTicks < _nextAllowedUtcTicks)
                    return null;

                var next = (now + slow.Cooldown).UtcTicks;
                var path = Path.Combine(slow.Directory!,
                    DumpFileName.Create(options.Dump.FileNamePrefix, "slow", now, TraceFormat.FileExtension));
                var window = slow.Window;
                _pending = Task.Run(() => Capture(window, startTimestamp, path, request, elapsed, next, sessionId));
                return _pending;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "EmberTrace could not schedule the slow request capture.");
                return null;
            }
        }
    }

    public async Task DrainAsync(CancellationToken cancellationToken)
    {
        Task pending;
        lock (_gate)
        {
            _draining = true;
            pending = _pending;
        }

        await pending.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private void Capture(TimeSpan window, long startTimestamp, string path, string request, TimeSpan elapsed,
        long next, long sessionId)
    {
        try
        {
            var session = Tracer.Default.Snapshot(WindowFor(window, startTimestamp), sessionId);
            if (session.EventCount > 0)
            {
                TraceFormat.Write(session, path);
                _nextAllowedUtcTicks = next;
                logger.LogWarning("EmberTrace captured {Request} ({Elapsed}) to {Path}.", request, elapsed, path);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "EmberTrace could not write the slow request capture to {Path}.", path);
        }
    }

    private static TimeSpan WindowFor(TimeSpan window, long startTimestamp)
    {
        if (window == TimeSpan.Zero)
            return TimeSpan.Zero;

        var sinceStart = Stopwatch.GetElapsedTime(startTimestamp);
        return sinceStart > window ? sinceStart : window;
    }
}