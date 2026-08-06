using Microsoft.Extensions.DependencyInjection;

namespace Showcase;

public sealed class PluginModule : IAppModule
{
    public string Name => "Showcase";

    // Must match the file emitted by client/vite.config.ts's build.lib.fileName.
    public string ClientEntryScript => "index.js";

    // Descriptive only (see the interface doc comment) — client/src/index.ts
    // is what actually calls host.addRoute() for each of these.
    public IReadOnlyList<ModuleRoute> GetRoutes() =>
    [
        new ModuleRoute("/showcase/overview", "OverviewPage", "showcase-overview"),
        new ModuleRoute("/showcase/modal", "ModalDemoPage", "showcase-modal"),
        new ModuleRoute("/showcase/events", "EventHookDemoPage", "showcase-events"),
    ];

    public void ConfigureServices(IServiceCollection services)
    {
        // DEMO ONLY: intentionally empty — every page this plugin
        // registers (see client/src/index.ts) is pure front-end, showing
        // off the menu/modal/event-hook mechanisms themselves rather than
        // any real backend logic (Weather/Calculator already cover that).
    }

    // Override IAppModule.InitializeAsync for slow async startup work (a
    // license check, warming a cache, opening a connection...) — PluginLoader
    // awaits it before considering this plugin loaded, and the shell's
    // startup overlay shows progress while it runs. No need to override it
    // if there's nothing slow to do.
    // public async Task InitializeAsync() { ... }

    // Override IAppModule.MapApi for a backend API this plugin's client
    // bundle can call — one handler per endpoint instead of a manual
    // if/switch, reachable at /api/Showcase/{subPath}. Same MapGet(...)
    // shape a NetVue.Host app itself uses for its own routes.
    // public void MapApi(IPluginApiBuilder api)
    // {
    //     api.MapGet("hello", query => new { message = "hello from Showcase" });
    // }

    // Or declare an endpoint as its own method instead, via [PluginApi] —
    // reachable the same way, mix and match with MapApi freely.
    // [PluginApi("hello")]
    // public object Hello(IReadOnlyDictionary<string, string> query) =>
    //     new { message = "hello from Showcase" };
}
