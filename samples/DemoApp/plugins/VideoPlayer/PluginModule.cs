using Microsoft.Extensions.DependencyInjection;

namespace VideoPlayer;

public sealed class PluginModule : IAppModule
{
    public string Name => "VideoPlayer";

    // Must match the file emitted by client/vite.config.ts's build.lib.fileName.
    public string ClientEntryScript => "index.js";

    public IReadOnlyList<ModuleRoute> GetRoutes() => [];

    public void ConfigureServices(IServiceCollection services)
    {
        // DEMO ONLY: intentionally empty. This plugin is pure front-end —
        // no backend services, no MapApi, no InitializeAsync override below.
        // Not every plugin needs any of those; see Weather/Calculator for
        // ones that do.
    }

    // Override IAppModule.InitializeAsync for slow async startup work (a
    // license check, warming a cache, opening a connection...) — PluginLoader
    // awaits it before considering this plugin loaded, and the shell's
    // startup overlay shows progress while it runs. No need to override it
    // if there's nothing slow to do.
    // public async Task InitializeAsync() { ... }

    // Override IAppModule.MapApi for a backend API this plugin's client
    // bundle can call — one handler per endpoint instead of a manual
    // if/switch, reachable at /api/VideoPlayer/{subPath}. Same MapGet(...)
    // shape a NetVue.Host app itself uses for its own routes.
    // public void MapApi(IPluginApiBuilder api)
    // {
    //     api.MapGet("hello", query => new { message = "hello from VideoPlayer" });
    // }

    // Or declare an endpoint as its own method instead, via [PluginApi] —
    // reachable the same way, mix and match with MapApi freely.
    // [PluginApi("hello")]
    // public object Hello(IReadOnlyDictionary<string, string> query) =>
    //     new { message = "hello from VideoPlayer" };
}
