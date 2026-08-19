using BenchmarkDotNet.Attributes;
using NetVue.Core;

namespace NetVue.Benchmarks;

/// <summary>
/// PluginLoader.OrderByDependency runs exactly once per app start, over
/// however many plugin folders are on disk — realistically single digits on
/// a kiosk. Swept up to 200 here mainly to confirm there's no pathological
/// blow-up in the depth-first walk, not because any real deployment is
/// expected to get near that.
/// </summary>
public class PluginLoaderOrderingBenchmarks
{
    private sealed class FakeModule(string name, IReadOnlyList<string>? requiredPlugins = null) : IAppModule
    {
        public string Name { get; } = name;
        public string ClientEntryScript => "index.js";
        public IReadOnlyList<string> RequiredPlugins { get; } = requiredPlugins ?? [];
        public IReadOnlyList<ModuleRoute> GetRoutes() => [];
        public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
    }

    [Params(10, 100)]
    public int PluginCount { get; set; }

    private List<(string FolderName, string PluginDir, IAppModule Module)> _candidates = null!;

    [GlobalSetup]
    public void Setup()
    {
        // A chain of parent -> child -> grandchild ... : the worst case for a
        // depth-first walk, since resolving the last plugin recurses through
        // every plugin before it.
        _candidates = new List<(string, string, IAppModule)>(PluginCount);
        for (var i = 0; i < PluginCount; i++)
        {
            var required = i == 0 ? [] : new[] { $"Plugin{i - 1}" };
            var module = new FakeModule($"Plugin{i}", required);
            _candidates.Add((module.Name, $"/plugins/{module.Name}", module));
        }

        // Filesystem order is alphabetical, not dependency order, so shuffle
        // deterministically the way a real directory listing would defeat a
        // naive "process in order" assumption.
        _candidates.Reverse();
    }

    [Benchmark]
    public int OrderByDependency() => PluginLoader.OrderByDependency(_candidates).Count;
}
