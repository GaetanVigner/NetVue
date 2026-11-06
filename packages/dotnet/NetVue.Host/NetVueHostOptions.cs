using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NetVue.Engine;

namespace NetVue.Host;

/// <summary>App-specific knobs for <see cref="NetVueHost.Run"/> — everything else about
/// running a NetVue app (plugin discovery, the startup overlay's backing endpoint, the
/// plugin API catch-all route) is fixed behavior, not configurable per app.</summary>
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

    /// <summary>Pass the app's own `string[] args` straight through — PhotinoServer parses
    /// a handful of its own flags out of these.</summary>
    public required string[] Args { get; init; }

    /// <summary>
    /// Register this app's own services — its Domain-to-Data composition
    /// root — into the shared container every plugin's <c>ConfigureServices</c>
    /// also contributes to. Invoked first, before any plugin has loaded, so
    /// these registrations are exactly the ones available immediately; a
    /// plugin registering, say, <c>IPaymentProvider</c> can itself depend on
    /// (constructor-inject) anything registered here, and gets the SAME
    /// singleton instance the app uses — nothing gets instantiated twice.
    /// <code>
    /// ConfigureServices = services => services.AddSingleton&lt;ICatalogRepository, InMemoryCatalogRepository&gt;(),
    /// </code>
    /// </summary>
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    /// <summary>
    /// Map this app's own backend endpoints directly on the real Kestrel
    /// <see cref="WebApplication"/> — plain ASP.NET Core Minimal APIs
    /// (MapGet/MapPost/etc. with normal JSON body binding), for an app whose
    /// presentation layer lives in the App project itself rather than (or in
    /// addition to) a plugin's <c>IAppModule.MapApi</c>. Invoked once, after
    /// the startup-status and plugin catch-all routes are registered but
    /// before the server starts serving — same ordering constraint as those:
    /// routes added after <c>RunAsync()</c> don't take effect for an
    /// already-running Kestrel instance.
    ///
    /// The <see cref="IServiceProvider"/> passed alongside the app resolves
    /// against <see cref="ConfigureServices"/>'s registrations immediately,
    /// and starts additionally resolving every plugin's registrations too
    /// once discovery finishes (see <see cref="SwappableServiceProvider"/>).
    /// NOTE: this is NOT `app.Services` (PhotinoServer builds and owns that
    /// one before this hook ever runs, so it can't reflect plugin
    /// registrations discovered afterward) — resolve explicitly from the
    /// `services` parameter inside each handler body (so the lookup happens
    /// per request, against whatever is current), not via a minimal-API
    /// `[FromServices]` constructor-style parameter, which would silently
    /// bind against `app.Services` instead:
    /// <code>
    /// ConfigureApi = (app, services) => app.MapGet("/api/catalog",
    ///     () => services.GetRequiredService&lt;ICatalogRepository&gt;().GetCatalog()),
    /// </code>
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
    ///
    /// Null is a deliberate, working default: an application that has not
    /// wired this up behaves exactly as before, with everything enabled.
    /// </summary>
    public IPluginActivationStore? ActivationStore { get; init; }

    /// <summary>
    /// The application's OWN background services — a catalogue cache to keep
    /// warm, a queue to drain. A plugin declares its own through
    /// <see cref="NetVue.Core.IAppModule.GetBackgroundServices"/> instead.
    ///
    /// Started as soon as the container is built, before plugin discovery, and
    /// stopped when the window closes. See
    /// <see cref="NetVue.Core.BackgroundServiceHost"/> for the guarantees:
    /// one instance per name, cancelled on shutdown, and a failure that stays
    /// inside the service that caused it.
    ///
    /// A plain, already-built list — which is exactly the problem for
    /// <see cref="TwoPhaseStartup"/>: building the service usually means
    /// building whatever it wraps (a catalogue cache holding a live database
    /// connection, say) BEFORE <c>Run</c> is even called, which is precisely
    /// the "app's own data loads before launch" this option exists to
    /// prevent. An app using <see cref="TwoPhaseStartup"/> should leave this
    /// empty and use <see cref="BackgroundServicesOnLaunch"/> instead; kept
    /// here, unchanged, for an app that isn't using two-phase startup at all.
    /// </summary>
    public IReadOnlyList<NetVue.Core.IBackgroundService> BackgroundServices { get; init; } = [];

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

    /// <summary>
    /// When true, splits startup into two phases instead of one:
    ///
    /// 1. **Pre-launch.** The window opens showing whatever the app's own
    ///    client renders for it (typically a settings/plugin-activation
    ///    screen — the SAME one <c>/plugin-settings</c> and
    ///    <c>/plugin-activation</c> already serve today). Plugins are
    ///    DISCOVERED (assemblies loaded, modules instantiated, settings
    ///    sections and activation exposed) but none of them is INITIALISED —
    ///    no plugin's <c>InitializeAsync</c> has run, no plugin background
    ///    service is started. <see cref="ConfigureServices"/> still runs
    ///    immediately (an app with genuinely cheap registrations may keep
    ///    using it), but <see cref="ConfigureServicesOnLaunch"/> and
    ///    <see cref="BackgroundServicesOnLaunch"/> do not — by construction,
    ///    since they don't exist until phase 2 asks for them.
    /// 2. **Launch.** Triggered by <c>POST /launch</c> (the app's own client
    ///    calls this — a button on the pre-launch screen, or an unattended
    ///    kiosk calling it itself after a timeout). Everything phase 1
    ///    deferred now runs: <see cref="ConfigureServicesOnLaunch"/>, then
    ///    every discovered plugin's <c>InitializeAsync</c> (respecting
    ///    whatever activation decisions were made during phase 1 — a plugin
    ///    switched off in the pre-launch screen never gets initialised at
    ///    all), then <see cref="BackgroundServicesOnLaunch"/>.
    ///
    /// False (the default) preserves today's single-phase behaviour exactly
    /// — nothing here is a behaviour change for an app that does not opt in.
    /// </summary>
    public bool TwoPhaseStartup { get; init; }

    /// <summary>
    /// Registers the app's own DATA-touching services — a catalogue
    /// repository backed by a live database connection, an order
    /// repository, anything that is genuinely "the app's own data" rather
    /// than a plain type registration. Only meaningful with
    /// <see cref="TwoPhaseStartup"/> set: invoked once, when launch is
    /// triggered, never during pre-launch. Ignored (never invoked) when
    /// <see cref="TwoPhaseStartup"/> is false — use
    /// <see cref="ConfigureServices"/> for a single-phase app instead.
    ///
    /// Runs after every plugin's <c>ConfigureServices</c> in this case (the
    /// reverse of the single-phase order, where the app registers first) —
    /// plugins are already known once launch is possible at all, but a
    /// plugin's own <c>ConfigureServices</c> having already run first is
    /// what let single-phase apps depend on plugin-registered types from
    /// their own registration; that ordering still holds because BOTH now
    /// run inside the SAME phase-2 pass, plugins first.
    /// </summary>
    public Action<IServiceCollection>? ConfigureServicesOnLaunch { get; init; }

    /// <summary>
    /// The two-phase equivalent of <see cref="BackgroundServices"/> — built
    /// from the FINAL, fully-composed service provider (so it can resolve a
    /// repository <see cref="ConfigureServicesOnLaunch"/> just registered,
    /// rather than closing over a value constructed too early), and started
    /// only once launch actually happens. Ignored when
    /// <see cref="TwoPhaseStartup"/> is false.
    /// <code>
    /// BackgroundServicesOnLaunch = services =>
    ///     [new CatalogRefreshService(services.GetRequiredService&lt;CachedCatalogRepository&gt;(), interval)],
    /// </code>
    /// </summary>
    public Func<IServiceProvider, IReadOnlyList<NetVue.Core.IBackgroundService>>? BackgroundServicesOnLaunch { get; init; }

    /// <summary>
    /// The app's own endpoints, declared once for every transport — the
    /// counterpart of <see cref="ConfigureApi"/> that does not depend on
    /// ASP.NET Core. Routes declared here answer identically under this host
    /// and under NetVue.Host.Tauri, so an app meant to run in both should
    /// prefer it. Exact paths; matched before the built-in endpoints and the
    /// plugin API.
    /// </summary>
    public Action<INetVueRouteBuilder, IServiceProvider>? ConfigureRoutes { get; init; }

    /// <summary>
    /// This host's options as the transport-independent engine sees them:
    /// plugins from the plugins/ folder, and manifest.json written to disk as
    /// before (Kestrel's static files answer it ahead of the engine).
    /// </summary>
    public NetVueEngineOptions ToEngineOptions() => new()
    {
        ContentRoot = AppContext.BaseDirectory,
        PluginSource = NetVuePluginSource.Folder,
        WriteManifestFile = true,
        ConfigureServices = ConfigureServices,
        ConfigureRoutes = ConfigureRoutes,
        ActivationStore = ActivationStore,
        BackgroundServices = BackgroundServices,
        TwoPhaseStartup = TwoPhaseStartup,
        ConfigureServicesOnLaunch = ConfigureServicesOnLaunch,
        BackgroundServicesOnLaunch = BackgroundServicesOnLaunch,
        ConfigureWindow = ConfigureWindow,
        CrossOriginIsolated = CrossOriginIsolated,
    };
}
