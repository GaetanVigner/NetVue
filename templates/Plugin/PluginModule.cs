using Microsoft.Extensions.DependencyInjection;

namespace NetVuePlugin;

public sealed class PluginModule : IAppModule
{
    public string Name => "NetVuePlugin";

    // Must match the file emitted by client/vite.config.ts's build.lib.fileName.
    public string ClientEntryScript => "index.js";

    public IReadOnlyList<ModuleRoute> GetRoutes() => [];

    public void ConfigureServices(IServiceCollection services)
    {
        // Register plugin-specific backend services here, e.g.:
        // services.AddSingleton<INetVuePluginService, NetVuePluginService>();
    }

    // Override IAppModule.InitializeAsync for slow async startup work (a
    // license check, warming a cache, opening a connection...) — PluginLoader
    // awaits it before considering this plugin loaded, and the shell's
    // startup overlay shows progress while it runs. No need to override it
    // if there's nothing slow to do.
    // public async Task InitializeAsync() { ... }

    // If InitializeAsync opened something — a connection, a native handle, a
    // file — implement IAsyncDisposable (or IDisposable) to close it: the
    // host calls it on shutdown and on every hot reload, just before this
    // plugin's assemblies are unloaded. Registrations into a
    // ProviderRegistry and AppEventBus subscriptions need no disposal.
    // public ValueTask DisposeAsync() { ... }

    // Override IAppModule.MapApi for a backend API this plugin's client
    // bundle can call — one handler per endpoint instead of a manual
    // if/switch, reachable at /api/NetVuePlugin/{subPath}. Same MapGet(...)
    // shape a NetVue.Host app itself uses for its own routes.
    // public void MapApi(IPluginApiBuilder api)
    // {
    //     api.MapGet("hello", query => new { message = "hello from NetVuePlugin" });
    // }

    // Or declare an endpoint as its own method instead, via [PluginApi] —
    // reachable the same way, mix and match with MapApi freely.
    // [PluginApi("hello")]
    // public object Hello(IReadOnlyDictionary<string, string> query) =>
    //     new { message = "hello from NetVuePlugin" };
}
