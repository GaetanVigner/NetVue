using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;

namespace NetVue.Core.Tests.FakePlugin;

/// <summary>
/// A real IAppModule implementation used by PluginLoaderTests — copied into
/// a fake plugin folder and loaded through PluginLoadContext, exercising the
/// actual assembly-loading path instead of just the dispatch logic.
/// InitializedName is only observable after InitializeAsync has actually
/// run, keeping the assertion valid even though the loaded instance lives in
/// a different AssemblyLoadContext than the test (a static field wouldn't be
/// shared across that boundary — Name crossing back through the shared
/// IAppModule interface is what's safe to read from the test).
/// </summary>
public sealed class TestPluginModule : IAppModule
{
    public const string NotInitializedName = "TestPluginModule";
    public const string InitializedName = "TestPluginModule-Initialized";

    private bool _initialized;

    public string Name => _initialized ? InitializedName : NotInitializedName;
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    public Task InitializeAsync()
    {
        _initialized = true;
        return Task.CompletedTask;
    }
}
