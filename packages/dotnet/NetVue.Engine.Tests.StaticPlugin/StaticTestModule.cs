using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;

namespace NetVue.Engine.Tests.StaticPlugin;

public sealed class StaticTestModule : IAppModule
{
    public string Name => "StaticTest";

    public string ClientEntryScript => "index.js";

    public IReadOnlyList<ModuleRoute> GetRoutes() => [new ModuleRoute("/static", "StaticView")];

    public void ConfigureServices(IServiceCollection services) { }

    public bool Initialized { get; private set; }

    public Task InitializeAsync()
    {
        Initialized = true;
        return Task.CompletedTask;
    }

    [PluginApi("add")]
    public object Add(IReadOnlyDictionary<string, string> query) =>
        new { sum = int.Parse(query["a"]) + int.Parse(query["b"]), at = (DateTime?)null };

    public void MapApi(IPluginApiBuilder api) =>
        api.MapPost("sum", request => request.ReadJson<SumRequest>() is { } body
            ? new { total = body.Values.Sum(), body.Label, count = body.Tags.Length }
            : new { error = "no body" });

    private sealed record SumRequest(List<double> Values, string Label, int[] Tags);
}
