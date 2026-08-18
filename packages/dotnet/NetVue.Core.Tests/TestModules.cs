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

/// <summary>Body shape POST tests deserialize into.</summary>
internal sealed record Payload(string Message);

/// <summary>Exercises MapPost, including a GET and a POST sharing one sub-path.</summary>
internal sealed class PostModule : IAppModule
{
    public string Name => "PostModule";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    public void MapApi(IPluginApiBuilder api)
    {
        api.MapPost("echo", request => (object?)request.ReadJson<Payload>()?.Message);
        api.MapPost("echoAsync", async request =>
        {
            await Task.Delay(1);
            return (object?)request.ReadJson<Payload>()?.Message;
        });
        api.MapGet("resource", _ => (object?)"read");
        api.MapPost("resource", _ => (object?)"written");
    }
}

/// <summary>[PluginApi] with Method = "POST" and the request parameter shape.</summary>
internal sealed class AttributedPostModule : IAppModule
{
    public string Name => "AttributedPostModule";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    [PluginApi("submit", Method = "POST")]
    public object? Submit(PluginApiRequest request) => request.ReadJson<Payload>()?.Message;
}
