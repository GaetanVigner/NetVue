using BenchmarkDotNet.Attributes;
using NetVue.Core;

namespace NetVue.Benchmarks;

/// <summary>
/// GET /background-services calls BackgroundServiceHost.GetStatus() on every
/// poll from a management/diagnostics screen — the same "asked repeatedly by
/// the shell" category as /plugin-health. ServiceCount is swept up to a
/// generous estimate (every plugin contributing a couple of background
/// services); in practice a kiosk has a handful at most.
///
/// Start() itself isn't benchmarked here: a successful call spawns a real
/// Task.Run that runs until cancelled, which isn't something to invoke
/// thousands of times in a micro-benchmark without leaking work per
/// iteration. It's also not a candidate for optimization the way GetStatus
/// is — Task.Run's cost is the mechanism that gives "dies with the process"
/// its guarantee (see BackgroundServiceHost's doc comment), not overhead to
/// trim, and it runs a handful of times total, at startup or on a settings
/// change, never per request.
/// </summary>
[MemoryDiagnoser]
public class BackgroundServiceHostBenchmarks
{
    private sealed class IdleService(string name) : IBackgroundService
    {
        public string Name { get; } = name;

        public Task RunAsync(CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);
    }

    [Params(1, 5, 20)]
    public int ServiceCount { get; set; }

    private BackgroundServiceHost _host = null!;

    [GlobalSetup]
    public void Setup()
    {
        _host = new BackgroundServiceHost();
        for (var i = 0; i < ServiceCount; i++)
        {
            _host.Start(new IdleService($"service-{i}"));
        }
    }

    [GlobalCleanup]
    public async Task Cleanup() => await _host.DisposeAsync();

    [Benchmark(Baseline = true)]
    public int GetStatus() => _host.GetStatus().Count;

    [Benchmark]
    public bool IsRegistered() => _host.IsRegistered("service-0");
}
