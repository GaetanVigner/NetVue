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

/// <summary>
/// [PluginApi] methods returning something more specific than object? — a
/// value type, and a reference type. PluginApiBuilder's fast path binds a
/// delegate directly to the method when the CLR's return-type covariance
/// allows it (any reference type, including a value type boxed as object
/// would NOT qualify); anything it can't bind falls back to
/// MethodInfo.Invoke. Both must produce the same result either way.
/// </summary>
internal sealed class ConcreteReturnTypeModule : IAppModule
{
    public string Name => "ConcreteReturnTypeModule";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    // Value type: CreateDelegate can't bind this to a delegate returning
    // object? (would need to insert a boxing conversion), so this exercises
    // MapAttributed's reflection fallback specifically.
    [PluginApi("count")]
    public int Count(IReadOnlyDictionary<string, string> query) => 42;

    // Reference type: covered by the CLR's ordinary covariant-return
    // delegate binding, so this exercises the fast path.
    [PluginApi("greeting")]
    public string Greeting(IReadOnlyDictionary<string, string> query) => "hello";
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

/// <summary>A plugin that lays the groundwork for a concern — the "Loyalty" case.</summary>
public sealed class ParentModule : IAppModule
{
    public static readonly List<string> InitOrder = [];

    public string Name => "Parent";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    public Task InitializeAsync()
    {
        InitOrder.Add(Name);
        return Task.CompletedTask;
    }
}

/// <summary>A provider-specific implementation that is meaningless without its parent.</summary>
public sealed class ChildModule : IAppModule
{
    public string Name => "Child";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<string> RequiredPlugins => ["Parent"];
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    public Task InitializeAsync()
    {
        ParentModule.InitOrder.Add(Name);
        return Task.CompletedTask;
    }
}

/// <summary>Requires something nobody installed.</summary>
public sealed class OrphanModule : IAppModule
{
    public string Name => "Orphan";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<string> RequiredPlugins => ["NotInstalled"];
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }
}

/// <summary>Reports itself unusable, so the host can decline to offer it.</summary>
public sealed class UnhealthyModule : IAppModule
{
    public string Name => "Unhealthy";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    public Task<PluginHealth> CheckHealthAsync() =>
        Task.FromResult(PluginHealth.Unavailable("Plus de papier."));
}

/// <summary>Categorised settings, the tab/sub-tab case.</summary>
public sealed class CategorisedSettingsModule : IAppModule
{
    public string Name => "Categorised";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }

    public IReadOnlyList<PluginSettingsSection> GetSettingsSections() =>
    [
        new PluginSettingsSection("nepting", "Nepting", [], Category: "Paiement", Group: "Terminaux"),
    ];
}

/// <summary>Half of a dependency cycle — a misconfiguration that must not crash startup.</summary>
public sealed class CycleAModule : IAppModule
{
    public string Name => "CycleA";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<string> RequiredPlugins => ["CycleB"];
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }
}

public sealed class CycleBModule : IAppModule
{
    public string Name => "CycleB";
    public string ClientEntryScript => "index.js";
    public IReadOnlyList<string> RequiredPlugins => ["CycleA"];
    public IReadOnlyList<ModuleRoute> GetRoutes() => [];
    public void ConfigureServices(IServiceCollection services) { }
}
