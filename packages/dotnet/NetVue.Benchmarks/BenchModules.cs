using NetVue.Core;

namespace NetVue.Benchmarks;

/// <summary>
/// Stand-ins for a "realistic" plugin: a handful of endpoints declared the
/// MapApi way, a handful more via [PluginApi], mirroring how the sample
/// plugins in samples/DemoApp actually mix the two. Used to benchmark
/// IAppModule.HandleApiRequestAsync's default implementation the same way
/// NetVue.Host's catch-all route calls it — once per incoming HTTP request.
/// </summary>
internal class RealisticPluginModule : IAppModule
{
    public virtual string Name => "RealisticPlugin";

    public string ClientEntryScript => "index.js";

    public IReadOnlyList<ModuleRoute> GetRoutes() => [];

    public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
    {
    }

    public void MapApi(IPluginApiBuilder api)
    {
        api.MapGet("status", _ => (object?)"ok");
        api.MapGet("config", query => (object?)new { value = query.GetValueOrDefault("key", "") });
        api.MapPost("start", request => (object?)request.ReadJson<Payload>());
    }

    [PluginApi("ping")]
    public object? Ping(IReadOnlyDictionary<string, string> query) => "pong";

    [PluginApi("echo")]
    public object? Echo(IReadOnlyDictionary<string, string> query) => query.GetValueOrDefault("value", "");

    [PluginApi("asyncEcho")]
    public async Task<object?> AsyncEcho(IReadOnlyDictionary<string, string> query)
    {
        await Task.Yield();
        return query.GetValueOrDefault("value", "");
    }

    [PluginApi("submit", Method = "POST")]
    public object? Submit(PluginApiRequest request) => request.ReadJson<Payload>();

    // Same dispatch mechanism as the GET/POST endpoints above — a
    // (verb, subPath) dictionary key and, for [PluginApi], the same cached
    // delegate fast path — so PluginApiDispatchBenchmarks uses this to show
    // that directly, rather than just asserting the other verbs cost nothing
    // extra because the mechanism doesn't distinguish them.
    [PluginApi("resource", Method = "PUT")]
    public object? Update(PluginApiRequest request) => request.ReadJson<Payload>();

    public sealed record Payload(string Message = "");
}

/// <summary>
/// The same plugin, opted into the pre-cache behaviour
/// (<see cref="IAppModule.RemapApiPerRequest"/>) so
/// PluginApiDispatchBenchmarks can measure the cached table against the
/// per-request rebuild it replaced, in one run, without checking out the old
/// code. This is the permanent "before" column.
/// </summary>
// IAppModule is re-listed deliberately. RealisticPluginModule already
// implements it, and a matching member added only in a derived class does NOT
// re-map an interface member the base type already satisfied — the first
// version of this benchmark declared RemapApiPerRequest here without re-listing
// the interface and measured the cached path twice. Re-implementing the
// interface on this type is what actually re-maps it.
internal sealed class RemappingPluginModule : RealisticPluginModule, IAppModule
{
    public override string Name => "RemappingPlugin";

    public bool RemapApiPerRequest => true;
}
