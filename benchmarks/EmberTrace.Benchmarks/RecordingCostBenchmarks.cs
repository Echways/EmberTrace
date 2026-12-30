using BenchmarkDotNet.Attributes;
using EmberTrace.Sessions;

namespace EmberTrace.Benchmarks;

[MemoryDiagnoser]
public class DisabledRecordingBenchmarks
{
    private readonly TracedService _service = new();

    [Benchmark]
    public void Scope()
    {
        using (Tracer.Scope(1)) { }
    }

    [Benchmark]
    public void Instant() => Tracer.Instant(1);

    [Benchmark]
    public int GeneratedSync() => _service.Work(1);

    [Benchmark]
    public ValueTask<int> GeneratedAsync() => _service.WorkAsync(1);
}

[MemoryDiagnoser]
public class ConcurrentRecordingBenchmarks
{
    private const int Operations = 65536;
    private readonly ParallelOptions _parallel = new();

    [Params(1, 4)]
    public int Workers { get; set; }

    [Params(1, 8, 127)]
    public int EveryN { get; set; }

    [GlobalSetup]
    public void Start()
    {
        _parallel.MaxDegreeOfParallelism = Workers;
        Tracer.Start(new SessionOptions
        {
            MaxTotalChunks = 64,
            OverflowPolicy = OverflowPolicy.DropOldest,
            SampleEveryNGlobal = EveryN
        });
    }

    [Benchmark(OperationsPerInvoke = Operations)]
    public void Instant()
    {
        Parallel.For(0, Workers, _parallel, _ =>
        {
            for (var i = 0; i < Operations / Workers; i++)
                Tracer.Instant(1);
        });
    }

    [GlobalCleanup]
    public void Stop() => Tracer.Stop();
}
