using Microsoft.Extensions.DependencyInjection;

namespace NetVue.Core;

/// <summary>
/// Contract every plugin assembly must implement exactly one of. Discovered at
/// runtime by <see cref="PluginLoader"/> — no central registration file needed,
/// dropping a plugin folder under the plugins directory is enough.
/// </summary>
public interface IAppModule
{
    /// <summary>Human-readable plugin name, also used as the manifest entry name.</summary>
    string Name { get; }

    /// <summary>
    /// File name (relative to this plugin's client/dist output) of the ES module
    /// the Vue shell should dynamically import, e.g. "index.js".
    /// </summary>
    string ClientEntryScript { get; }

    /// <summary>
    /// Routes this plugin contributes. Purely descriptive metadata shipped in
    /// manifest.json — the plugin's own client bundle is responsible for
    /// actually calling router.addRoute() when it registers itself.
    /// </summary>
    IReadOnlyList<ModuleRoute> GetRoutes();

    /// <summary>Register plugin-specific backend services into the host's DI container.</summary>
    void ConfigureServices(IServiceCollection services);

    /// <summary>
    /// Optional async initialization, run once after construction and before
    /// the plugin is considered loaded — an async license check, warming a
    /// cache, opening a connection. Defaults to a no-op so existing plugins
    /// don't need to implement it.
    ///
    /// Prefer this over blocking work in the constructor or in
    /// ConfigureServices: PluginLoader properly awaits it, so slow
    /// initialization yields the thread back to the pool instead of holding
    /// one hostage (which e.g. Thread.Sleep in a constructor would do).
    /// </summary>
    Task InitializeAsync() => Task.CompletedTask;

    /// <summary>
    /// Register this plugin's backend endpoints, one handler per sub-path,
    /// each reachable at /api/{this plugin's folder name}/{subPath}:
    ///
    ///   public void MapApi(IPluginApiBuilder api)
    ///   {
    ///       api.MapGet("current", query => new { message = "hello" });
    ///   }
    ///
    /// No manual if/switch on subPath needed, same MapGet(...) shape a
    /// NetVue.Host app itself uses for its own routes. Defaults to a
    /// no-op so existing plugins don't need to implement it.
    ///
    /// This isn't the only way to declare an endpoint — see
    /// <see cref="PluginApiAttribute"/> for a one-method-per-endpoint
    /// alternative using an attribute instead. Both populate the same
    /// registry; use whichever fits a given endpoint better, even within
    /// the same plugin.
    /// </summary>
    void MapApi(IPluginApiBuilder api) { }

    /// <summary>
    /// Lower-level entry point behind <see cref="MapApi"/> and
    /// <see cref="PluginApiAttribute"/> — its default implementation builds
    /// a <see cref="PluginApiBuilder"/>, scans this instance for
    /// [PluginApi]-attributed methods, calls MapApi on it, and dispatches
    /// through whatever was registered either way. Override this directly
    /// instead only if you need something MapGet can't express (reading the
    /// raw subPath yourself, for example).
    ///
    /// Registered as a single catch-all route by NetVue.Host, upfront,
    /// before the server starts: routes added after that point don't take
    /// effect for already-running Kestrel (confirmed — ASP.NET Core's
    /// endpoint routing doesn't observe additions once request dispatch has
    /// started), which is exactly the situation plugin discovery is in,
    /// since it runs on a background thread after the server is already
    /// serving the startup overlay. The host dispatches to whichever
    /// module's HandleApiRequestAsync matches at request time instead.
    /// </summary>
    Task<object?> HandleApiRequestAsync(string subPath, IReadOnlyDictionary<string, string> query)
    {
        var builder = new PluginApiBuilder();
        builder.MapAttributed(this);
        MapApi(builder);
        return builder.DispatchAsync(subPath, query);
    }
}
