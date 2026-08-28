using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;

namespace NetVue.Host;

/// <summary>
/// Runs a NetVue app: opens a Photino window backed by a Kestrel static file server,
/// scans `plugins/` on a background thread while the window is already open (reporting
/// progress the Vue shell's startup overlay polls), and dispatches each plugin's backend
/// API calls through a single catch-all route. Call once from the app's own
/// `[STAThread] static void Main` — everything here is fixed "framework" behavior; only
/// <see cref="NetVueHostOptions"/> varies per app.
/// </summary>
public static class NetVueHost
{
    // NetVueJsonContext.Default first: the source-generated fast path for the
    // handful of shapes this host itself serializes (manifest.json,
    // /startup-status, /plugin-health, /plugin-settings). Falls through to
    // reflection (DefaultJsonTypeInfoResolver) for everything else, which is
    // required, not incidental — DispatchToPluginAsync serializes whatever
    // object a plugin's own handler returns, a type this assembly can't
    // enumerate ahead of time to source-generate for.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = JsonTypeInfoResolver.Combine(NetVueJsonContext.Default, new DefaultJsonTypeInfoResolver()),
    };

    /// <summary>
    /// The activation settings, or an empty bag when the app lends no store.
    ///
    /// Empty means every plugin stays enabled, which is exactly how the host
    /// behaved before activation existed — an application that has not wired
    /// this up must not suddenly lose its plugins.
    /// </summary>
    private static IReadOnlyDictionary<string, string> ReadActivationSettings(NetVueHostOptions options)
    {
        try
        {
            return options.ActivationStore?.Read() ?? EmptySettings;
        }
        catch (Exception e)
        {
            // A settings store that throws must not take startup down, and
            // must not silently disable everything either.
            Console.Error.WriteLine($"[activation] Lecture des réglages impossible : {e.Message}");
            return EmptySettings;
        }
    }

    private static readonly IReadOnlyDictionary<string, string> EmptySettings =
        new Dictionary<string, string>();

    public static void Run(NetVueHostOptions options)
    {
        // PhotinoServer.CreateStaticFileServer resolves its content/web root
        // relative to Directory.GetCurrentDirectory(), which is whatever
        // directory the process was launched from (varies: F5 in Visual
        // Studio, `dotnet run` from a different folder, double-clicking the
        // .exe). Anchoring it to this assembly's own folder makes wwwroot
        // resolution independent of how the app was launched.
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);

        var progress = new StartupProgress();
        var apiModules = new ConcurrentDictionary<string, IAppModule>();

        // One runner for every background service in the process — the app's own
        // and each active plugin's. Created here, before discovery, because
        // discovery is what hands it the plugin services; stopped after the
        // window's event loop returns, at the bottom of this method.
        var backgroundServices = new BackgroundServiceHost();
        backgroundServices.ServiceFailed += (name, error) =>
            Console.Error.WriteLine($"[service {name}] {error.Message}");

        // Every plugin found on disk, active or not, and the activation verdict
        // for each. Kept apart from apiModules because that one holds only what
        // is EXPOSED, while the settings screen has to show — and offer to
        // switch on — the plugins that are currently off.
        var installed = new List<PluginActivationDescriptor>();
        IReadOnlyDictionary<string, PluginActivationStatus> activation =
            new Dictionary<string, PluginActivationStatus>();
        // Populated by discovery below, read by the /plugin-settings endpoint
        // registered before RunAsync — same late-population pattern as
        // apiModules, and for the same reason (routes can't be added once
        // Kestrel is serving), so it needs the same concurrency-safe shape.
        //
        // The MODULES, not their sections. This used to hold the sections
        // themselves, snapshotted during discovery, and that was wrong twice
        // over: discovery runs before InitializeAsync, so a plugin that builds
        // its settings from something it constructs there had nothing to
        // report yet; and a frozen list cannot describe a plugin whose fields
        // depend on its own configuration — a template picker that must grow
        // a field per placeholder in the chosen file, say. Asking the module
        // each time costs one virtual call per settings-screen load.
        var settingsModules = new ConcurrentDictionary<string, IAppModule>();

        // One shared IServiceCollection for the whole process: the app's own
        // ConfigureServices registers first, so anything a plugin's
        // ConfigureServices later adds can depend on (constructor-inject)
        // the app's services and reuse the exact same singleton instances —
        // nothing gets built twice. See SwappableServiceProvider's doc
        // comment for why this can't just be `app.Services`.
        var services = new ServiceCollection();
        options.ConfigureServices?.Invoke(services);
        var appServices = new SwappableServiceProvider(services.BuildServiceProvider());

// Our own Kestrel host rather than PhotinoServer.CreateStaticFileServer.
        // See NetVueStaticFileServer for the measurements: about 11 MB of working
        // set and a third of the startup time, from using the slim builder and
        // not registering logging providers nothing in this host writes to. It
        // also drops Photino.NET.Server, a net6.0 library whose upstream has not
        // moved since 2026-03-26.
        var webApp = NetVueStaticFileServer.Create(options.Args, out string baseUrl, options.CrossOriginIsolated);

        // Polled by the Vue shell's startup overlay while plugin discovery
        // below runs on a background thread. Deliberately plain HTTP, not a
        // message pushed into the native window: Photino's SendWebMessage
        // crashes when called from any thread other than the one blocked
        // inside PhotinoWindow.WaitForClose() (reproduced during
        // development), and discovery has to run concurrently with the
        // window being open for the overlay to be useful at all — see
        // StartupProgress's doc comment for the full story.
        webApp.MapGet("/startup-status", () => progress.Snapshot());

        // One catch-all route covering every verb IPluginApiBuilder supports,
        // for every plugin's optional backend API, registered once, upfront,
        // before RunAsync(). Routes added to a WebApplication AFTER
        // RunAsync() has started do not take effect for live requests —
        // confirmed via testing — which matters here because plugins are
        // only known once discovery (below) finishes, on a background
        // thread, after this server is already serving the startup overlay.
        // So instead of registering a route per plugin, this dispatches
        // dynamically through apiModules, which discovery populates as each
        // plugin loads — no route-table change needed for that, it's just a
        // dictionary read per request.
        //
        // One MapMethods call rather than one Map* call per verb: a single
        // route with several accepted methods, not several competing routes
        // for the route matcher to consider — the same dispatch either way,
        // since DispatchToPluginAsync itself decides what to do with
        // request.Method. No OPTIONS: see IPluginApiBuilder's doc comment
        // for why that one is a host/CORS-middleware concern, not a plugin
        // endpoint's.
        webApp.MapMethods(
            "/api/{plugin}/{*subPath}",
            ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE"],
            (string plugin, string? subPath, HttpRequest request) =>
                DispatchToPluginAsync(apiModules, plugin, subPath, request));

        // Every loaded plugin's settings schema, including plugins with no
        // client bundle (which never appear in manifest.json) — see
        // PluginSettingsManifest for why this isn't part of that file. The
        // host app's management screen reads this to render configuration for
        // plugins it knows nothing about at build time.
        // Asked repeatedly by the shell, not once at startup: a plugin's health
        // changes while the app runs — a roll empties, a terminal is unplugged
        // — which is exactly what distinguishes this from InitializeAsync.
        //
        // Every plugin is probed in parallel and each failure is contained: one
        // plugin that hangs or throws must not deny the operator the state of
        // all the others.
        // What the settings screen reads to draw each plugin's switch and its
        // state. Served even for disabled plugins: hiding a switched-off plugin
        // here would leave no way to switch it back on.
        webApp.MapGet("/plugin-activation", () => Results.Json(
            activation.Values
                .OrderBy(a => a.Plugin, StringComparer.Ordinal)
                .Select(a => new PluginActivationReport(
                    a.Plugin, a.State.ToString(), a.CanBeDisabled, a.BlockedBy))
                .ToArray(),
            JsonOptions));

        // The dry run. An operator sees what a switch would take with it BEFORE
        // confirming, which is the whole reason this is a separate call rather
        // than a side effect of the write below.
        webApp.MapGet("/plugin-activation/impact", (string plugin, bool enable) => Results.Json(
            PluginActivation.PreviewChange(installed, ReadActivationSettings(options), plugin, enable),
            JsonOptions));

        // Writes ONE key — the operator's own decision. The dependents follow
        // by derivation, never by writing their keys too: see
        // NetVue.Core's PluginActivation on why cascading by write destroys
        // choices that cannot then be recovered.
        webApp.MapPost("/plugin-activation", (PluginActivationChange change) =>
        {
            if (options.ActivationStore is null)
            {
                return Results.Problem("No activation store is configured.", statusCode: 501);
            }

            var impact = PluginActivation.PreviewChange(
                installed, ReadActivationSettings(options), change.Plugin, change.Enable);
            if (!impact.Allowed)
            {
                return Results.Problem(
                    $"'{change.Plugin}' cannot be switched {(change.Enable ? "on" : "off")}.", statusCode: 409);
            }

            options.ActivationStore.Write(
                PluginActivation.SettingKey(change.Plugin), change.Enable ? "1" : "0");
            activation = PluginActivation.Resolve(installed, ReadActivationSettings(options));

            // The shell must reload to apply it: plugin bundles are imported
            // once and Vue cannot un-register a card, so a live toggle would
            // leave a card on screen for a plugin the host no longer exposes.
            // Said plainly here rather than pretended otherwise.
            return Results.Json(new { applied = true, reloadRequired = true, impact }, JsonOptions);
        });

        // What is actually running in the background, and what failed. A cache
        // that silently stopped refreshing is otherwise invisible: the screens
        // keep serving the last data they had, looking entirely healthy.
        webApp.MapGet("/background-services", () => Results.Json(
            backgroundServices.GetStatus().Select(BackgroundServiceReport.From).ToArray(), JsonOptions));

        webApp.MapGet("/plugin-health", async () =>
        {
            var probes = apiModules.Values.Select(async module =>
            {
                try
                {
                    var health = await module.CheckHealthAsync().ConfigureAwait(false);
                    return new PluginHealthReport(module.Name, health.State.ToString(), health.Reason, health.IsUsable);
                }
                catch (Exception e)
                {
                    // Unknown, not Unavailable: a plugin that cannot answer is
                    // not thereby broken, and treating it as broken would
                    // disable it on the strength of our own failure.
                    return new PluginHealthReport(module.Name, nameof(PluginHealthState.Unknown), e.Message, true);
                }
            });

            var reports = await Task.WhenAll(probes).ConfigureAwait(false);
            return Results.Json(reports.OrderBy(r => r.Plugin, StringComparer.Ordinal).ToArray(), JsonOptions);
        });

        webApp.MapGet("/plugin-settings", () => Results.Json(
            new PluginSettingsManifest([.. settingsModules
                .Select(entry => new PluginSettingsGroup(entry.Key, DescribeSettings(entry.Value)))
                .Where(group => group.Sections.Count > 0)
                .OrderBy(group => group.Plugin, StringComparer.Ordinal)]),
            JsonOptions));

        // Only meaningful with TwoPhaseStartup: completed once, by the
        // /launch handler below, the moment an operator (or the app itself)
        // asks to proceed past the pre-launch screen.
        // RunContinuationsAsynchronously so TrySetResult (running on a
        // Kestrel request thread) doesn't itself run the phase-2 continuation
        // inline — that continuation belongs on the background thread
        // DiscoverPluginsAndWriteManifestAsync/RunTwoPhaseStartupAsync
        // already runs on, not on a request thread answering /launch.
        var launchRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (options.TwoPhaseStartup)
        {
            // The app's own client calls this — a button on the pre-launch
            // screen, or an unattended kiosk calling it itself after a
            // timeout. Idempotent: a second call while phase 2 is already
            // running (or done) is a no-op, not an error, since a client
            // retry or a double-click must not matter.
            webApp.MapPost("/launch", () =>
            {
                launchRequested.TrySetResult();
                return Results.Accepted();
            });
        }

        // App-owned endpoints (this app's own presentation layer, as opposed
        // to a plugin's) — mapped last so they can freely use more specific
        // routes than the plugin catch-all above without route-ordering
        // surprises, but still before RunAsync() per the ordering constraint
        // noted on ConfigureApi's doc comment.
        options.ConfigureApi?.Invoke(webApp, appServices);

        webApp.RunAsync();

        // Started before discovery, not after: the app's own services depend on
        // the app's own container, which is already built, and making them wait
        // on plugin loading would delay the first catalogue refresh behind
        // however long the slowest plugin takes to initialise. For a
        // TwoPhaseStartup app this list is expected to be empty (see
        // BackgroundServices's doc comment) — starting an empty list is a
        // no-op either way.
        backgroundServices.StartAll(options.BackgroundServices);

        string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (options.TwoPhaseStartup)
        {
            _ = Task.Run(() => RunTwoPhaseStartupAsync(
                wwwroot, progress, apiModules, settingsModules, services, appServices,
                options, installed, resolved => activation = resolved, backgroundServices, launchRequested));
        }
        else
        {
            _ = Task.Run(() => DiscoverPluginsAndWriteManifestAsync(
                wwwroot, progress, apiModules, settingsModules, services, appServices,
                options, installed, resolved => activation = resolved, backgroundServices));
        }

        string appUrl = options.IsDebugMode ? options.DebugServerUrl : $"{baseUrl}/index.html";
        Console.WriteLine($"Serving Vue app at {appUrl}");

        // Window.json (if present, next to this app's .exe) provides the
        // defaults; ConfigureWindow — if the app set one — runs after, so it
        // always wins for whatever it touches. See WindowSpec's doc comment
        // for why neither of these know anything about Photino: window
        // creation itself is delegated to an IWindowRuntime (PhotinoWindowRuntime
        // today), the one seam that would need a new implementation if the
        // underlying windowing library ever changes.
        var windowSpec = WindowConfigLoader.Load();
        options.ConfigureWindow?.Invoke(windowSpec);

        IWindowRuntime windowRuntime = new PhotinoWindowRuntime();
        windowRuntime.Run(windowSpec, appUrl); // Starts the application event loop

        // The window has closed, so the app is going. Cancel every background
        // service and give them a bounded moment to finish what they were
        // writing — see BackgroundServiceHost.StopTimeout for why bounded.
        //
        // GetAwaiter().GetResult() rather than an async Main: Run() must stay
        // synchronous because it is called from a [STAThread] entry point, and
        // this is the last statement in the process either way.
        backgroundServices.StopAllAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Shared by every verb the catch-all route answers: all of them do the
    /// same module lookup and hand off to
    /// <see cref="IAppModule.HandleApiRequestAsync"/>, differing only in
    /// whether there's a body to read.
    /// </summary>
    private static async Task<IResult> DispatchToPluginAsync(
        ConcurrentDictionary<string, IAppModule> apiModules, string plugin, string? subPath, HttpRequest request)
    {
        if (!apiModules.TryGetValue(plugin, out var module))
        {
            return Results.NotFound();
        }

        var result = await module.HandleApiRequestAsync(new PluginApiRequest
        {
            Method = request.Method.ToUpperInvariant(),
            SubPath = subPath ?? "",
            Query = ToQueryDictionary(request.Query),
            // The bytes that arrived, not a string built from them. See
            // PluginApiRequest.BodyUtf8 for why: a StreamReader here produced a
            // UTF-16 string that ReadJson<T> then transcoded straight back to
            // UTF-8, so the same body existed in three representations per
            // write request. Measured in NetVue.Benchmarks'
            // RequestBodyBenchmarks.
            BodyUtf8 = RequestMayHaveBody(request.Method)
                ? await ReadBodyUtf8Async(request)
                : ReadOnlyMemory<byte>.Empty,
        });

        return result is null ? Results.NotFound() : Results.Json(result, JsonOptions);
    }

    /// <summary>
    /// The request body as the bytes it arrived as, in one exactly-sized array.
    ///
    /// Exactly-sized rather than a pooled buffer on purpose. A rented array
    /// would have to be returned once the handler finishes, and nothing stops a
    /// plugin from holding on to the <see cref="PluginApiRequest"/> past that
    /// point — a handler that stashes the request for later, or an async
    /// handler whose continuation outlives the dispatch. Returning a buffer
    /// still referenced elsewhere corrupts whatever rents it next, silently,
    /// which is a far worse trade than one array per write request. The
    /// transcode and the intermediate string are what this removes; the single
    /// allocation is what it keeps.
    ///
    /// <c>ContentLength</c> is present for every request Kestrel accepts with a
    /// body that is not chunked, which covers the Vue shell's own fetch calls;
    /// the fallback copies through a MemoryStream for the chunked case.
    /// </summary>
    private static async Task<ReadOnlyMemory<byte>> ReadBodyUtf8Async(HttpRequest request)
    {
        if (request.ContentLength is { } length)
        {
            if (length == 0)
            {
                return ReadOnlyMemory<byte>.Empty;
            }

            var buffer = new byte[length];
            await request.Body.ReadExactlyAsync(buffer).ConfigureAwait(false);
            return buffer;
        }

        using var copy = new MemoryStream();
        await request.Body.CopyToAsync(copy).ConfigureAwait(false);
        return copy.ToArray();
    }

    // GET and HEAD are the only two verbs in IPluginApiBuilder's supported
    // set that never carry a body (see its doc comment) — everything else
    // (POST/PUT/PATCH/DELETE) is read. Internal, not private, so
    // NetVue.Host.Tests can pin this decision down per verb without standing
    // up a real Kestrel server, same reasoning as ToQueryDictionary.
    internal static bool RequestMayHaveBody(string method) =>
        !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method);

    // A GET with no query string is the common case (most plugin endpoints
    // in samples/DemoApp take none), so it's worth not allocating for: the
    // shared empty FrozenDictionary costs nothing per request, versus LINQ's
    // ToDictionary allocating a fresh (even if empty) Dictionary every time.
    // When there IS a query string, presizing to request.Query.Count avoids
    // the resize-as-you-go a default-capacity Dictionary would do.
    private static readonly IReadOnlyDictionary<string, string> EmptyQuery = FrozenDictionary<string, string>.Empty;

    // Internal (not private) so NetVue.Host.Tests can exercise it directly —
    // covering it through DispatchToPluginAsync would mean standing up a real
    // Kestrel server, which nothing else in this codebase does either.
    internal static IReadOnlyDictionary<string, string> ToQueryDictionary(IQueryCollection query)
    {
        if (query.Count == 0)
        {
            return EmptyQuery;
        }

        var result = new Dictionary<string, string>(query.Count);
        foreach (var pair in query)
        {
            result[pair.Key] = pair.Value.ToString();
        }

        return result;
    }

    /// <summary>
    /// Scans the plugins directory, lets each plugin register its backend
    /// services, publishes each plugin's built Vue bundle under wwwroot so the
    /// static file server can reach it, and writes wwwroot/manifest.json for
    /// the Vue shell to fetch once startup is done.
    /// </summary>
    private static async Task DiscoverPluginsAndWriteManifestAsync(
        string wwwroot, StartupProgress progress, ConcurrentDictionary<string, IAppModule> apiModules,
        ConcurrentDictionary<string, IAppModule> settingsModules,
        ServiceCollection services, SwappableServiceProvider appServices,
        NetVueHostOptions options,
        List<PluginActivationDescriptor> installed,
        Action<IReadOnlyDictionary<string, PluginActivationStatus>> publishActivation,
        BackgroundServiceHost backgroundServices)
    {
        var publishedPluginsDir = Path.Combine(wwwroot, "plugins");
        if (Directory.Exists(publishedPluginsDir))
        {
            // Clear out anything published by a previous run so removed/renamed
            // plugins don't linger.
            Directory.Delete(publishedPluginsDir, recursive: true);
        }

        var pluginsRoot = PluginPathResolver.Resolve();
        // appServices, not a snapshot: it's the swappable provider, so a
        // plugin that stores it in UseServices and resolves lazily at request
        // time sees the fully composed container, including services
        // registered by plugins loaded after it.
        //
        // readActivationSettings is passed through so a plugin an operator
        // switched off never gets InitializeAsync called at all — see
        // PluginLoader.LoadAllAsync's doc comment on that parameter for the
        // bug this closes (a disabled payment provider that could still
        // register itself and be chosen for a real transaction).
        var loadedPlugins = await PluginLoader.LoadAllAsync(
            pluginsRoot, progress, appServices, () => ReadActivationSettings(options));

        var manifestEntries = new List<PluginManifestEntry>();

        // Activation is resolved ONCE, here, for the whole set — the cascade
        // needs every plugin's RequiredPlugins before it can decide about any
        // of them.
        //
        // Then it gates EXPOSURE, and that is the point. Previously nothing
        // enforced activation at all: each plugin invented its own ENABLED key
        // and each client card polled a bespoke status endpoint to decide
        // whether to draw itself — a check that runs AFTER the card is already
        // registered, and that failed open, so a switched-off plugin appeared
        // anyway. A plugin that is off is now simply absent from the manifest:
        // its bundle is never imported, so its cards never exist and there is
        // nothing to hide.
        var descriptors = loadedPlugins
            .Select(p => new PluginActivationDescriptor(
                p.Module.Name, p.Module.RequiredPlugins, p.Module.EnabledByDefault, p.Module.CanBeDisabled))
            .ToList();
        installed.AddRange(descriptors);
        var activation = PluginActivation.Resolve(installed, ReadActivationSettings(options));
        // Handed back to Run's local so the endpoints mapped there — which are
        // live before discovery finishes — answer with the real verdict rather
        // than an empty map.
        publishActivation(activation);

        foreach (var plugin in loadedPlugins)
        {
            var active = activation.GetValueOrDefault(plugin.Module.Name)?.IsEnabled ?? true;

            // ConfigureServices runs regardless. A disabled plugin must not be
            // reachable, but its SERVICES may still be what a sibling compiles
            // against, and a half-built container fails in ways far harder to
            // read than an unreachable plugin.
            plugin.Module.ConfigureServices(services);

            // Its own activation switch stays editable even when it is off —
            // otherwise switching a plugin back on would mean editing the
            // settings file by hand.
            settingsModules[plugin.Module.Name] = plugin.Module;

            if (!active)
            {
                progress.Report($"{plugin.FolderName}: désactivé");
                continue;
            }

            // Reachable at /api/{plugin.FolderName}/{subPath} — see the
            // catch-all route above and IAppModule.HandleApiRequestAsync.
            apiModules[plugin.FolderName] = plugin.Module;

            // Only for an ACTIVE plugin, and before the client-bundle check
            // below: a plugin may be backend-only and still have a cache to
            // keep warm, so its services must not depend on it shipping a UI.
            //
            // The runner refuses duplicates by name, so a plugin whose services
            // somehow get offered twice starts one loop, not two.
            foreach (var service in plugin.Module.GetBackgroundServices())
            {
                if (!backgroundServices.Start(service))
                {
                    progress.Report($"{plugin.FolderName}: service '{service.Name}' déjà démarré");
                }
            }

            if (!Directory.Exists(plugin.ClientDistPath))
            {
                Console.WriteLine($"Plugin '{plugin.Module.Name}' has no built client bundle at " +
                    $"'{plugin.ClientDistPath}' — run its client's `npm run build` first. Skipping.");
                continue;
            }

            var publishDir = Path.Combine(publishedPluginsDir, plugin.FolderName);
            CopyDirectory(plugin.ClientDistPath, publishDir);

            // Vite's library-mode build names extracted CSS "style.css" by
            // default — see PluginManifestEntry.StyleSheet's doc comment for
            // why this has to be tracked and loaded separately from the JS.
            var styleSheetPath = Path.Combine(plugin.ClientDistPath, "style.css");
            var styleSheetUrl = File.Exists(styleSheetPath)
                ? $"/plugins/{plugin.FolderName}/style.css"
                : null;

            manifestEntries.Add(new PluginManifestEntry(
                plugin.Module.Name,
                $"/plugins/{plugin.FolderName}/{plugin.Module.ClientEntryScript}",
                plugin.Module.GetRoutes(),
                styleSheetUrl));
        }

        // Rebuild once every plugin has had a chance to add to `services` —
        // this is the step that turns "the app's own services" into "the
        // app's services plus every plugin's", and it's the one PopinaKiosk2
        // (and any app relying on plugin-provided services, e.g. a payment
        // or loyalty provider) needs reported distinctly: dependency
        // composition can itself be non-trivial work, worth its own visible
        // tick on the startup overlay rather than being silently folded into
        // "Ready".
        progress.Report("Composing services");
        appServices.Swap(services.BuildServiceProvider());

        var manifest = new PluginManifest(manifestEntries);
        Directory.CreateDirectory(wwwroot);
        File.WriteAllText(
            Path.Combine(wwwroot, "manifest.json"),
            JsonSerializer.Serialize(manifest, JsonOptions));

        // Only after this point are manifest.json AND appServices guaranteed
        // to reflect every plugin above — that's why the Vue shell waits for
        // Done before fetching the manifest or making any real API call (see
        // the Client's startup/waitForStartup.ts).
        progress.Complete();
    }

    /// <summary>
    /// The <see cref="NetVueHostOptions.TwoPhaseStartup"/> replacement for
    /// <see cref="DiscoverPluginsAndWriteManifestAsync"/>: the same end state
    /// (apiModules/settingsModules/manifest.json/appServices all reflecting
    /// every active plugin, progress marked Done), reached in two stages with
    /// a real wait in between rather than one uninterrupted pass.
    ///
    /// **Phase 1 — pre-launch.** Only <see cref="PluginLoader.Discover"/>
    /// runs: every plugin's module is instantiated (so its Name,
    /// RequiredPlugins, settings sections and activation switch are all
    /// readable and, for activation, WRITABLE — an operator can switch a
    /// plugin off here and it will simply never be initialised in phase 2),
    /// but no plugin's <c>ConfigureServices</c> or <c>InitializeAsync</c> has
    /// run, no plugin background service exists, and nothing from
    /// <see cref="NetVueHostOptions.ConfigureServicesOnLaunch"/> or
    /// <see cref="NetVueHostOptions.BackgroundServicesOnLaunch"/> exists
    /// either — by construction, since this method hasn't asked for them
    /// yet. <see cref="StartupProgress.MarkAwaitingLaunch"/> tells the Vue
    /// shell to show its pre-launch screen instead of the loading overlay.
    ///
    /// **The wait.** This method's own background thread — not the Photino
    /// window's message-loop thread, which is already blocked inside
    /// <c>IWindowRuntime.Run</c> by the time <see cref="Run"/> even gets
    /// here — simply awaits <paramref name="launchRequested"/>, which the
    /// <c>POST /launch</c> handler mapped in <see cref="Run"/> completes.
    ///
    /// **Phase 2 — launch.** Everything phase 1 deferred, in the same order
    /// <see cref="DiscoverPluginsAndWriteManifestAsync"/> would have run it
    /// for a single-phase app, PLUS <see cref="NetVueHostOptions.ConfigureServicesOnLaunch"/>
    /// (after every plugin's own <c>ConfigureServices</c> — see that
    /// property's doc comment for why the ordering is reversed from the
    /// single-phase case) and <see cref="NetVueHostOptions.BackgroundServicesOnLaunch"/>
    /// (built from the final, fully-composed container, so it can resolve
    /// whatever either of the above just registered).
    /// </summary>
    private static async Task RunTwoPhaseStartupAsync(
        string wwwroot, StartupProgress progress, ConcurrentDictionary<string, IAppModule> apiModules,
        ConcurrentDictionary<string, IAppModule> settingsModules,
        ServiceCollection services, SwappableServiceProvider appServices,
        NetVueHostOptions options,
        List<PluginActivationDescriptor> installed,
        Action<IReadOnlyDictionary<string, PluginActivationStatus>> publishActivation,
        BackgroundServiceHost backgroundServices,
        TaskCompletionSource launchRequested)
    {
        var pluginsRoot = PluginPathResolver.Resolve();

        // Phase 1: no plugin code beyond its own constructor runs here.
        var discovered = PluginLoader.Discover(pluginsRoot, progress);

        var descriptors = PluginLoader.DescribeActivation(discovered);
        installed.AddRange(descriptors);
        var activation = PluginActivation.Resolve(installed, ReadActivationSettings(options));
        publishActivation(activation);

        foreach (var plugin in discovered)
        {
            // Settings and the activation switch must be visible — and, for
            // activation, actionable — for every discovered plugin on the
            // pre-launch screen, active or not; that screen IS the mechanism
            // for switching one back on.
            settingsModules[plugin.Module.Name] = plugin.Module;
        }

        progress.MarkAwaitingLaunch();

        await launchRequested.Task.ConfigureAwait(false);

        progress.BeginLaunch();

        // Re-read: an operator may have flipped a switch on the pre-launch
        // screen since phase 1 resolved this. InitializeAsync itself also
        // re-resolves internally (see its own doc comment) — this copy is
        // what the foreach below and the /plugin-activation endpoint use in
        // the meantime.
        var loadedPlugins = await PluginLoader.InitializeAsync(
            discovered, progress, appServices, () => ReadActivationSettings(options));

        activation = PluginActivation.Resolve(installed, ReadActivationSettings(options));
        publishActivation(activation);

        var manifestEntries = new List<PluginManifestEntry>();
        var publishedPluginsDir = Path.Combine(wwwroot, "plugins");
        if (Directory.Exists(publishedPluginsDir))
        {
            Directory.Delete(publishedPluginsDir, recursive: true);
        }

        foreach (var plugin in loadedPlugins)
        {
            var active = activation.GetValueOrDefault(plugin.Module.Name)?.IsEnabled ?? true;

            // ConfigureServices runs regardless — see
            // DiscoverPluginsAndWriteManifestAsync's identical line for why.
            plugin.Module.ConfigureServices(services);
            settingsModules[plugin.Module.Name] = plugin.Module;

            if (!active)
            {
                progress.Report($"{plugin.FolderName}: désactivé");
                continue;
            }

            apiModules[plugin.FolderName] = plugin.Module;

            foreach (var service in plugin.Module.GetBackgroundServices())
            {
                if (!backgroundServices.Start(service))
                {
                    progress.Report($"{plugin.FolderName}: service '{service.Name}' déjà démarré");
                }
            }

            if (!Directory.Exists(plugin.ClientDistPath))
            {
                Console.WriteLine($"Plugin '{plugin.Module.Name}' has no built client bundle at " +
                    $"'{plugin.ClientDistPath}' — run its client's `npm run build` first. Skipping.");
                continue;
            }

            var publishDir = Path.Combine(publishedPluginsDir, plugin.FolderName);
            CopyDirectory(plugin.ClientDistPath, publishDir);

            var styleSheetPath = Path.Combine(plugin.ClientDistPath, "style.css");
            var styleSheetUrl = File.Exists(styleSheetPath)
                ? $"/plugins/{plugin.FolderName}/style.css"
                : null;

            manifestEntries.Add(new PluginManifestEntry(
                plugin.Module.Name,
                $"/plugins/{plugin.FolderName}/{plugin.Module.ClientEntryScript}",
                plugin.Module.GetRoutes(),
                styleSheetUrl));
        }

        // The app's OWN data-touching registrations — deliberately deferred
        // until an operator actually asked the app to launch, which is the
        // whole point of TwoPhaseStartup. Runs after every plugin's
        // ConfigureServices; see that property's doc comment for why.
        options.ConfigureServicesOnLaunch?.Invoke(services);

        progress.Report("Composing services");
        appServices.Swap(services.BuildServiceProvider());

        // Built from the FINAL container, so it can resolve anything either
        // a plugin or ConfigureServicesOnLaunch just registered.
        if (options.BackgroundServicesOnLaunch is { } factory)
        {
            foreach (var service in factory(appServices))
            {
                if (!backgroundServices.Start(service))
                {
                    progress.Report($"service '{service.Name}' déjà démarré");
                }
            }
        }

        var manifest = new PluginManifest(manifestEntries);
        Directory.CreateDirectory(wwwroot);
        File.WriteAllText(
            Path.Combine(wwwroot, "manifest.json"),
            JsonSerializer.Serialize(manifest, JsonOptions));

        progress.Complete();
    }

    /// <summary>
    /// A plugin's settings sections, or none if asking it threw.
    ///
    /// GetSettingsSections is now called per request rather than once at
    /// startup, so it runs plugin code while an operator is looking at the
    /// settings screen. A plugin that enumerates printers, reads a template
    /// off disk or otherwise touches the outside world can fail there, and one
    /// plugin having a bad day must not blank out every other plugin's
    /// settings — the operator may well be opening the screen precisely to fix
    /// it.
    /// </summary>
    internal static IReadOnlyList<PluginSettingsSection> DescribeSettings(IAppModule module)
    {
        try
        {
            return module.GetSettingsSections();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Plugin '{module.Name}' failed to describe its settings: {e.Message}");
            return [];
        }
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
        }
    }
}
