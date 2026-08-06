using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;

namespace NetVue.Core.Tests;

/// <summary>Exercises IAppModule.MapApi (the builder-style dispatch).</summary>
internal sealed class MapApiModule : IAppModule
{
    public string Name => "MapApiModule";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    public void MapApi(IPluginApiBuilder api)
    {
        api.MapGet("sync", query => (object?)query.GetValueOrDefault("value"));
        api.MapGet("async", async query =>
        {
            await Task.Delay(1);
            return (object?)query.GetValueOrDefault("value");
        });
    }
}

/// <summary>Exercises [PluginApi]-attributed dispatch, both sync and async.</summary>
internal sealed class AttributedModule : IAppModule
{
    public string Name => "AttributedModule";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    [PluginApi("sync")]
    public object? Sync(IReadOnlyDictionary<string, string> query) => query.GetValueOrDefault("value");

    [PluginApi("async")]
    public async Task<object?> Async(IReadOnlyDictionary<string, string> query)
    {
        await Task.Delay(1);
        return query.GetValueOrDefault("value");
    }
}

/// <summary>Mixes MapApi and [PluginApi] in the same module — both should be reachable.</summary>
internal sealed class MixedModule : IAppModule
{
    public string Name => "MixedModule";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    public void MapApi(IPluginApiBuilder api) =>
        api.MapGet("viaMapApi", _ => (object?)"from-mapapi");

    [PluginApi("viaAttribute")]
    public object? ViaAttribute(IReadOnlyDictionary<string, string> query) => "from-attribute";
}

/// <summary>[PluginApi] on a method whose signature doesn't match the required shape.</summary>
internal sealed class BadSignatureModule : IAppModule
{
    public string Name => "BadSignatureModule";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    [PluginApi("bad")]
    public object? Bad(string notADictionary) => notADictionary;
}
