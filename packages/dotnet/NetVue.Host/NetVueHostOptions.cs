using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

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
    /// </summary>
    public IReadOnlyList<NetVue.Core.IBackgroundService> BackgroundServices { get; init; } = [];
}
