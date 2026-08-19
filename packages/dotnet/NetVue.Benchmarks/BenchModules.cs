using NetVue.Core;

namespace NetVue.Benchmarks;

/// <summary>
/// Stand-ins for a "realistic" plugin: a handful of endpoints declared the
/// MapApi way, a handful more via [PluginApi], mirroring how the sample
/// plugins in samples/DemoApp actually mix the two. Used to benchmark
/// IAppModule.HandleApiRequestAsync's default implementation the same way
/// NetVue.Host's catch-all route calls it — once per incoming HTTP request.
/// </summary>
internal sealed class RealisticPluginModule : IAppModule
{
    public string Name => "RealisticPlugin";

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

    public sealed record Payload(string Message = "");
}
