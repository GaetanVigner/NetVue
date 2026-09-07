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

    // Same endpoints, RemapApiPerRequest = true — the behaviour every module
    // had before the dispatch table was cached. Kept as a live benchmark row
    // rather than a note in the README so the win cannot silently regress.
    private readonly RemappingPluginModule _remapping = new();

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

    // These two do the SAME work (ReadJson<Payload> on the same body) and
    // differ only in verb — POST vs PUT — which is what actually isolates
    // the dispatch mechanism's own cost per verb. Comparing either of these
    // against a query-only GET benchmark above would NOT do that: it would
    // mostly be measuring JSON deserialization (reflection-based —
    // PluginApiRequest.ReadJson<T>'s T is plugin-defined, so it can't be
    // source-generated the way NetVueJsonContext's fixed DTOs are), which
    // every body-carrying verb pays for and no query-only verb does.
    [Benchmark]
    public Task<object?> DispatchViaAttribute_PostVerb() =>
        ((IAppModule)_module).HandleApiRequestAsync(PluginApiRequest.Post("submit", """{"message":"x"}"""));

    [Benchmark]
    public Task<object?> DispatchViaAttribute_PutVerb() =>
        ((IAppModule)_module).HandleApiRequestAsync(PluginApiRequest.Put("resource", """{"message":"x"}"""));

    // ── Cached table vs. the per-request rebuild it replaced ──────────────

    [Benchmark(Description = "Rebuild per request (old default) — MapApi")]
    public Task<object?> Remapping_DispatchViaMapApi() =>
        ((IAppModule)_remapping).HandleApiRequestAsync(PluginApiRequest.Get("status"));

    [Benchmark(Description = "Rebuild per request (old default) — [PluginApi]")]
    public Task<object?> Remapping_DispatchViaAttribute() =>
        ((IAppModule)_remapping).HandleApiRequestAsync(PluginApiRequest.Get("echo", _query));

    [Benchmark(Description = "Rebuild per request (old default) — miss")]
    public Task<object?> Remapping_DispatchUnmatchedSubPath() =>
        ((IAppModule)_remapping).HandleApiRequestAsync(PluginApiRequest.Get("does-not-exist"));
}
