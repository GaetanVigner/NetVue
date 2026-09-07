using Microsoft.Extensions.DependencyInjection;

namespace VoxelGame;

public sealed class PluginModule : IAppModule
{
    public string Name => "VoxelGame";

    // Must match the file emitted by client/vite.config.ts's build.lib.fileName.
    public string ClientEntryScript => "index.js";

    // Descriptive only (see the interface doc comment) — client/src/index.ts
    // is what actually calls host.addRoute() for this. The landing card
    // (registered in the same file via host.registerCard) has no route of
    // its own: clicking it navigates here, to the exact same Three.js world
    // rendered full screen instead of inside a card-sized preview.
    public IReadOnlyList<ModuleRoute> GetRoutes() =>
    [
        new ModuleRoute("/voxelgame/play", "VoxelGamePage", "voxelgame-play"),
    ];

    public void ConfigureServices(IServiceCollection services)
    {
        // DEMO ONLY: intentionally empty. This plugin is pure front-end —
        // the voxel world is generated and rendered entirely client-side
        // (see client/src/voxel/world.ts), no backend services needed.
    }

    // Override IAppModule.InitializeAsync for slow async startup work (a
    // license check, warming a cache, opening a connection...) — PluginLoader
    // awaits it before considering this plugin loaded, and the shell's
    // startup overlay shows progress while it runs. No need to override it
    // if there's nothing slow to do.
    // public async Task InitializeAsync() { ... }

    // Override IAppModule.MapApi for a backend API this plugin's client
    // bundle can call — one handler per endpoint instead of a manual
    // if/switch, reachable at /api/VoxelGame/{subPath}. Same MapGet(...)
    // shape a NetVue.Host app itself uses for its own routes.
    // public void MapApi(IPluginApiBuilder api)
    // {
    //     api.MapGet("hello", query => new { message = "hello from VoxelGame" });
    // }
}
