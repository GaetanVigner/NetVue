using Microsoft.Extensions.DependencyInjection;

namespace NetVue.Core;

/// <summary>
/// Contract every plugin assembly must implement exactly one of. Discovered at
/// runtime by <see cref="PluginLoader"/> — no central registration file needed,
/// dropping a plugin folder under the plugins directory is enough.
///
/// **Disposal.** A module that holds a resource — a connection, a native
/// handle, a file lock, a subscription it did not take through the event bus
/// — implements <see cref="IAsyncDisposable"/> (preferred) or
/// <see cref="IDisposable"/>. The host calls it when the application shuts
/// down and, more importantly, on every hot reload
/// (<see cref="IAppLifecycle.ReloadAsync"/>), just before the plugin's load
/// context is unloaded: a resource that is not released there outlives the
/// code that owned it. Registrations into a <see cref="ProviderRegistry{TProvider}"/>
/// and subscriptions on <see cref="AppEventBus"/> need no disposal — the host
/// empties both itself.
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
    /// Hands the plugin the host's service provider, before
    /// <see cref="InitializeAsync"/>. This is how a plugin *resolves* a host
    /// service — <see cref="ConfigureServices"/> only lets it *register* one,
    /// which isn't enough for a plugin that needs to read something the host
    /// owns (a settings store, a document/asset store, a repository).
    ///
    /// Store this provider and resolve from it lazily, at request time. Do
    /// NOT resolve here and keep the result — two separate reasons, and the
    /// second one fails silently:
    ///
    /// 1. Plugins discovered after this one haven't registered their services
    ///    yet, so the container is incomplete at this point.
    /// 2. The host REBUILDS the container once discovery finishes (that's what
    ///    makes plugin registrations take effect — see
    ///    <c>NetVue.Host.SwappableServiceProvider</c>). A service registered
    ///    by type rather than by instance is constructed once per built
    ///    provider, so a resolved reference captured here can be a discarded
    ///    twin of the object the rest of the app ends up using — a plugin
    ///    writing to it appears to work and changes nothing.
    ///
    /// The provider handed over is the swappable one, so resolving through it
    /// at request time always sees the final container. By then the shell's
    /// startup overlay has already blocked real API calls until composition
    /// finished, so nothing observable resolves against a stale container.
    ///
    /// Defaults to a no-op, so a plugin needing nothing from the host ignores it.
    /// </summary>
    void UseServices(IServiceProvider services) { }

    /// <summary>
    /// Optional async initialization, run once after construction and before
    /// the plugin is considered loaded — an async license check, warming a
    /// cache, opening a connection, registering into a
    /// <see cref="ProviderRegistry{TProvider}"/>.
    ///
    /// Prefer this over blocking work in the constructor or in
    /// ConfigureServices: PluginLoader properly awaits it, so slow
    /// initialization yields the thread back to the pool instead of holding
    /// one hostage (which e.g. Thread.Sleep in a constructor would do).
    /// </summary>
    Task InitializeAsync() => Task.CompletedTask;

    /// <summary>
    /// Settings sections this plugin contributes to the host's management
    /// screen, shipped in manifest.json for the shell to render. See
    /// <see cref="PluginSettingsSection"/> for why a plugin declares its own
    /// configuration rather than the host hard-coding it. Defaults to none.
    /// </summary>
    IReadOnlyList<PluginSettingsSection> GetSettingsSections() => [];

    /// <summary>
    /// Plugins this one needs in order to work, by <see cref="Name"/>.
    /// Defaults to none.
    ///
    /// The case this exists for: one plugin lays the groundwork for a concern —
    /// a loyalty parent that owns the contract, the registry and the account
    /// screen — and others implement it for a specific provider. The children
    /// are meaningless without the parent, and installing them alone should
    /// say so rather than half-work.
    ///
    /// A plugin whose requirements are missing is SKIPPED with a reported
    /// reason, not fatal. These appliances are updated remotely and a partial
    /// deployment must not leave one unable to start: a kiosk that boots
    /// missing a payment method can still be fixed from the management screen,
    /// one that refuses to boot needs someone on site.
    /// </summary>
    IReadOnlyList<string> RequiredPlugins => [];

    /// <summary>
    /// Whether an operator may switch this plugin off. Defaults to true.
    ///
    /// False for a plugin the application cannot run without — one that owns a
    /// contract everything else depends on. Declaring it here rather than
    /// leaving the host to special-case names keeps the knowledge with the
    /// plugin, and makes the switch simply absent from the settings screen
    /// instead of present and refusing.
    /// </summary>
    bool CanBeDisabled => true;

    /// <summary>
    /// Whether the plugin is active on a fresh install, before anyone opens the
    /// settings screen. Defaults to true.
    ///
    /// False is the right answer for anything that needs configuration to do
    /// its job — a card terminal with no address, a remote service with no
    /// token. Shipping such a plugin switched ON means its first act is to
    /// fail, which is what makes an operator distrust the whole screen.
    /// </summary>
    bool EnabledByDefault => true;

    /// <summary>
    /// Whether this plugin can actually do its job right now — a printer is
    /// present, the card terminal answers, the remote API responds.
    ///
    /// Distinct from <see cref="InitializeAsync"/>, which runs once at startup
    /// and says whether the plugin LOADED. This is asked repeatedly afterwards,
    /// because the answer changes: a paper roll empties mid-service and a
    /// terminal gets unplugged. The host uses it to decide whether to offer the
    /// plugin at all.
    ///
    /// Must not throw and must not block for long — the host may call it while
    /// an operator waits on a settings screen. Anything slow or uncertain
    /// should answer <see cref="PluginHealth.Unknown"/>; see that method for
    /// why unknown is treated as usable rather than as a failure.
    ///
    /// Defaults to Unknown, so a plugin written before this contract existed
    /// keeps working untouched.
    /// </summary>
    Task<PluginHealth> CheckHealthAsync() => Task.FromResult(PluginHealth.Unknown());

    /// <summary>
    /// Long-running work this plugin needs: a cache to keep warm, a remote
    /// system to poll, a folder to sweep. Defaults to none.
    ///
    /// Declared here rather than started in <see cref="InitializeAsync"/>, and
    /// the difference matters. A plugin that spawned its own loop would own the
    /// three things that go wrong with background work on an appliance —
    /// starting twice, outliving the app, taking the app down when it throws —
    /// and would get them wrong differently in every plugin. Handing the
    /// services over lets one runner
    /// (<see cref="BackgroundServiceHost"/>) get them right once.
    ///
    /// Called only for a plugin that is actually ACTIVE, so a disabled plugin
    /// has no loop running against a dependency it was switched off to avoid.
    /// </summary>
    IReadOnlyList<IBackgroundService> GetBackgroundServices() => [];

    /// <summary>
    /// Register this plugin's backend endpoints, one handler per verb and
    /// sub-path, each reachable at /api/{this plugin's folder name}/{subPath}:
    ///
    ///   public void MapApi(IPluginApiBuilder api)
    ///   {
    ///       api.MapGet("current", query => new { message = "hello" });
    ///       api.MapPost("start", request => Start(request.ReadJson&lt;StartPayload&gt;()));
    ///   }
    ///
    /// No manual if/switch on subPath needed, same MapGet/MapPost shape a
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
    /// instead only if you need something MapGet/MapPost can't express
    /// (matching sub-paths by prefix yourself, for example).
    ///
    /// Registered as two catch-all routes by NetVue.Host (one per verb),
    /// upfront, before the server starts: routes added after that point don't
    /// take effect for already-running Kestrel (confirmed — ASP.NET Core's
    /// endpoint routing doesn't observe additions once request dispatch has
    /// started), which is exactly the situation plugin discovery is in,
    /// since it runs on a background thread after the server is already
    /// serving the startup overlay. The host dispatches to whichever
    /// module's HandleApiRequestAsync matches at request time instead.
    /// </summary>
    Task<object?> HandleApiRequestAsync(PluginApiRequest request) =>
        PluginApiBuilder.DispatchAsync(this, request);

    /// <summary>
    /// Whether <see cref="MapApi"/> must be re-run for every request instead
    /// of once per module instance. Defaults to false, which is what almost
    /// every plugin wants.
    ///
    /// The routing table a plugin declares is a property of the plugin, not
    /// of the request: a handler receives its
    /// <see cref="PluginApiRequest"/> — verb, sub-path, query, body — as an
    /// argument at dispatch time, so mapping once and dispatching many times
    /// gives an identical result to remapping every time, for every handler
    /// shape this contract documents. Building it once is therefore the
    /// default; see <see cref="PluginApiBuilder"/>'s DispatchAsync for what
    /// that saves (the whole per-request build, previously ~1.5 KB and the
    /// bulk of a request's allocations).
    ///
    /// Return true only if this module's MapApi captures something that
    /// changes between requests — a value read out of a field at map time
    /// rather than at call time, for instance. Doing so restores the
    /// original per-request rebuild for this module alone, at that cost.
    /// If you are unsure: read your own MapApi, and if every lambda in it
    /// uses only its parameter and `this`, the answer is false.
    /// </summary>
    bool RemapApiPerRequest => false;
}
