using BenchmarkDotNet.Attributes;
using NetVue.Core;

namespace NetVue.Benchmarks;

/// <summary>
/// The one genuinely hot path in this codebase: NetVue.Host's catch-all
/// /api/{plugin}/{subPath} route calls IAppModule.HandleApiRequestAsync once
/// per incoming request, and its default implementation re-scans the module
/// instance for [PluginApi] methods every single time (see
/// PluginApiBuilder.MapAttributed's doc comment). Everything else in this
/// repo runs once at startup or is bounded by a handful of plugins/providers;
/// this is the only spot a busy kiosk (order screen polling, a payment
/// plugin's status endpoint) calls many times a second.
/// </summary>
[MemoryDiagnoser]
public class PluginApiDispatchBenchmarks
{
    private readonly RealisticPluginModule _module = new();
    private readonly IReadOnlyDictionary<string, string> _query = new Dictionary<string, string> { ["value"] = "x" };

    [Benchmark(Baseline = true)]
    public Task<object?> DispatchViaMapApi() =>
        ((IAppModule)_module).HandleApiRequestAsync(PluginApiRequest.Get("status"));

    [Benchmark]
    public Task<object?> DispatchViaAttribute() =>
        ((IAppModule)_module).HandleApiRequestAsync(PluginApiRequest.Get("echo", _query));

    [Benchmark]
    public Task<object?> DispatchViaAsyncAttribute() =>
        ((IAppModule)_module).HandleApiRequestAsync(PluginApiRequest.Get("asyncEcho", _query));

    [Benchmark]
    public Task<object?> DispatchUnmatchedSubPath() =>
        ((IAppModule)_module).HandleApiRequestAsync(PluginApiRequest.Get("does-not-exist"));
}
