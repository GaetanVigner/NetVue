using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;

namespace NetVue.Host;

/// <summary>App-specific knobs for <see cref="NetVueHost.Run"/> — everything else about
/// running a NetVue app (plugin discovery, the startup overlay's backing endpoint, the
/// plugin API catch-all route, the lifecycle) is fixed behavior, not configurable per app.</summary>
public sealed class NetVueHostOptions
{
    /// <summary>
    /// Customize the window beyond what Window.json specifies (or set it up
    /// entirely, if there's no Window.json next to the app's executable) —
    /// runs after the file, if any, has already been bound, so anything set
    /// here always wins for this run:
    /// <code>
    /// ConfigureWindow = window => window.Fullscreen = ShouldRunKiosk(),
    /// </code>
    /// </summary>
    public Action<WindowSpec>? ConfigureWindow { get; init; }

    /// <summary>When true, loads <see cref="DebugServerUrl"/> (a Vite dev server) instead
    /// of the built wwwroot/index.html — set this, then separately run `npm run dev` in
    /// the Client project alongside this app for frontend hot-reload.</summary>
    public bool IsDebugMode { get; init; }

    public string DebugServerUrl { get; init; } = "http://localhost:5173";

    /// <summary>Pass the app's own `string[] args` straight through — the host reads
    /// <c>--safe-mode</c> out of them, and Kestrel parses a handful of its own flags.</summary>
    public required string[] Args { get; init; }

    /// <summary>
    /// The application's composition root: registers its own services into
    /// the container every plugin's <c>ConfigureServices</c> also contributes
    /// to. Invoked first, before any plugin has loaded, so these registrations
    /// are exactly the ones available immediately; a plugin registering, say,
    /// <c>IPaymentProvider</c> can itself depend on (constructor-inject)
    /// anything registered here.
    ///
    /// **Runs once per composition, not once per process.** The first boot
    /// and every hot reload (<see cref="IAppLifecycle.ReloadAsync"/>) call it
    /// against a fresh <see cref="IServiceCollection"/>. Two consequences:
    ///
    /// 1. It must not capture process state — no local of <c>Main</c> mutated
    ///    from inside, no <c>static</c> written here and read elsewhere. It
    ///    builds a container from inputs; that is all.
    /// 2. Anything that must survive a reload (a settings store, a document
    ///    folder, an open database connection the app chooses to keep) is
    ///    created BEFORE <see cref="NetVueHost.Run"/> and registered here as an
    ///    instance (<c>services.AddSingleton&lt;IFoo&gt;(foo)</c>). Anything
    ///    registered by type is rebuilt with the container, which is the
    ///    right default for everything else.
    /// <code>
    /// ConfigureServices = services => services.AddSingleton&lt;ICatalogRepository&gt;(catalog),
    /// </code>
    /// </summary>
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    /// <summary>
    /// The app's compile-time modules: <see cref="IAppModule"/> instances
    /// linked into the host rather than loaded from <c>plugins/</c>. Same
    /// contract, same lifecycle (dependency order, activation, settings,
    /// health, API dispatch, background services, dispose on reload), so a
    /// module and a plugin are the same thing in two forms — and moving one
    /// between the forms is moving a folder. Modules compose BEFORE the
    /// plugins found on disk, so a plugin may depend on a module through
    /// <see cref="IAppModule.RequiredPlugins"/>.
    ///
    /// What a compile-time module does not have: a load context (it is never
    /// unloaded) and a client bundle of its own (its screens are compiled
    /// into the shell). What it may have in addition: minimal-API endpoints
    /// through <see cref="IEndpointModule"/>.
    ///
    /// Instances, not types: they live for the process and see every
    /// composition, exactly like <see cref="ConfigureServices"/>. A module
    /// holding state that must survive a reload keeps it on the instance.
    /// </summary>
    public IReadOnlyList<IAppModule> Modules { get; init; } = [];

    /// <summary>
    /// Map this app's own backend endpoints directly on the real Kestrel
    /// <see cref="WebApplication"/> — plain ASP.NET Core Minimal APIs
    /// (MapGet/MapPost/etc. with normal JSON body binding), for an app whose
    /// presentation layer lives in the App project itself rather than (or in
    /// addition to) a plugin's <c>IAppModule.MapApi</c>. Invoked once, after
    /// the host's own routes are registered but before the server starts
    /// serving — routes added after that point don't take effect for an
    /// already-running Kestrel instance.
    ///
    /// The <see cref="IServiceProvider"/> passed alongside the app always
    /// resolves against the CURRENT composition — the one built by the latest
    /// <see cref="ConfigureServices"/> run and every active plugin. Resolve
    /// from it inside each handler body (so the lookup happens per request),
    /// never via a minimal-API <c>[FromServices]</c> parameter, which would
    /// silently bind against Kestrel's own, plugin-less <c>app.Services</c>:
    /// <code>
    /// ConfigureApi = (app, services) => app.MapGet("/api/catalog",
    ///     () => services.GetRequiredService&lt;ICatalogRepository&gt;().GetCatalog()),
    /// </code>
    /// The same provider resolves <see cref="IAppLifecycle"/>, which is how an
    /// app endpoint asks for a reload.
    /// </summary>
    public Action<WebApplication, IServiceProvider>? ConfigureApi { get; init; }

    /// <summary>
    /// How the host reads and writes plugin activation
    /// (<c>PLUGIN_&lt;NAME&gt;_ENABLED</c>), or null to leave every plugin
    /// enabled.
    ///
    /// The framework deliberately ships no settings service — an application
    /// already has one, and imposing a second would mean two stores to keep in
    /// step. But activation cannot be a plugin's private business: a host that
    /// cannot see a plugin is switched off publishes it anyway, which is
    /// precisely the bug this exists to fix. So the app lends its store.
    /// </summary>
    public IPluginActivationStore? ActivationStore { get; init; }

    /// <summary>
    /// The application's OWN background services, as already-built instances
    /// — a catalogue cache to keep warm, a queue to drain. A plugin declares
    /// its own through <see cref="IAppModule.GetBackgroundServices"/> instead.
    ///
    /// Started once per composition, from the final container, and stopped
    /// before the next one (or when the window closes). The SAME instances
    /// are restarted on reload, so a service listed here must be re-runnable:
    /// <see cref="PeriodicBackgroundService"/> is, by construction. A service
    /// that must be rebuilt per composition belongs in
    /// <see cref="BackgroundServicesFactory"/>.
    /// </summary>
    public IReadOnlyList<IBackgroundService> BackgroundServices { get; init; } = [];

    /// <summary>
    /// Background services built from the composed container, once per
    /// composition — for a service that depends on something
    /// <see cref="ConfigureServices"/> or a plugin registered, and must be
    /// rebuilt with it:
    /// <code>
    /// BackgroundServicesFactory = services =>
    ///     [new CatalogRefreshService(services.GetRequiredService&lt;CachedCatalogRepository&gt;(), interval)],
    /// </code>
    /// </summary>
    public Func<IServiceProvider, IReadOnlyList<IBackgroundService>>? BackgroundServicesFactory { get; init; }

    /// <summary>
    /// The application's veto on <see cref="IAppLifecycle.ReloadAsync"/>:
    /// returns a reason to refuse, or null to allow. Consulted on every
    /// reload request, before anything is torn down.
    ///
    /// This is where "not while a customer is paying" lives. The host knows
    /// nothing about transactions; the application does, and says so here in
    /// one sentence an operator can read.
    /// </summary>
    public Func<string?>? ReloadGuard { get; init; }

    /// <summary>
    /// Start in <see cref="LifecycleState.SafeMode"/>: compose the application
    /// without initialising any plugin, so an operator can fix a configuration
    /// that stopped the normal start, then <see cref="IAppLifecycle.ReloadAsync"/>
    /// to leave it.
    ///
    /// Null (the default) decides from the environment: <c>--safe-mode</c> in
    /// <see cref="Args"/>, or <c>NETVUE_SAFE_MODE=1</c>. An application with its
    /// own reason — a boot marker saying the last start never reached Running
    /// — sets this explicitly. The host ALSO falls back to safe mode on its own
    /// when a composition throws, whatever this says.
    /// </summary>
    public bool? SafeMode { get; init; }

    /// <summary>
    /// Which <see cref="AppEventBus"/> events are forwarded to the Vue shell
    /// over the server-to-client channel (<c>GET /events</c>). Null forwards
    /// every event; an application with payloads that must not reach the
    /// browser — a sale with a customer's details, say — filters here.
    /// Lifecycle events (<see cref="LifecycleEvents"/>) are always forwarded,
    /// since the shell depends on them to reload its page.
    /// </summary>
    public Func<AppEvent, bool>? ForwardEventToClient { get; init; }

    /// <summary>
    /// Where plugins are scanned for. Null (the default) resolves exactly as
    /// before: <c>NETVUE_PLUGINS_DIR</c>, else <c>plugins/</c> relative to the
    /// solution/app. Set for a test that stages its own plugin folders.
    /// </summary>
    public string? PluginsRoot { get; init; }

    /// <summary>
    /// Where the shell's static files live and where <c>manifest.json</c> and
    /// the published plugin bundles are written. Null (the default) is
    /// <c>wwwroot/</c> next to the executable. Set for a test.
    /// </summary>
    public string? WebRoot { get; init; }

    /// <summary>
    /// Serve every response with the three cross-origin isolation headers, so
    /// the WebView grants <c>SharedArrayBuffer</c> and, with it, WebAssembly
    /// threads. Defaults to false.
    ///
    /// Turn this on for an app hosting a compute-heavy WASM module that wants
    /// more than one core — an Emscripten port of a game or simulation engine
    /// being the case it exists for. Verified against this framework's own
    /// WebView: with the headers, <c>crossOriginIsolated</c> and
    /// <c>SharedArrayBuffer</c> are both available; without them, neither is.
    ///
    /// Not free, which is why it is opt-in.
    /// <c>Cross-Origin-Embedder-Policy: require-corp</c> blocks every
    /// cross-origin subresource that does not carry
    /// <c>Cross-Origin-Resource-Policy</c> — so an app embedding a third-party
    /// iframe, font or script has to get that resource CORP-clean first, or it
    /// simply stops loading.
    /// </summary>
    public bool CrossOriginIsolated { get; init; }
}
