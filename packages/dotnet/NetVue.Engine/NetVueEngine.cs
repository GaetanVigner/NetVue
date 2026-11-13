using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;
using NetVue.Host;

namespace NetVue.Engine;

/// <summary>The body of a successful POST /plugin-activation.</summary>
public sealed record ActivationChangeResult(bool Applied, bool ReloadRequired, PluginActivationImpact Impact);

/// <summary>
/// A NetVue application with the transport taken out: plugin discovery (from a
/// folder or compiled in), activation, the manifest, the built-in endpoints
/// (/startup-status, /plugin-activation…, /plugin-health, /plugin-settings,
/// /background-services, /launch) and the plugin API (/api/{plugin}/…), all
/// behind one <see cref="HandleAsync"/>.
///
/// **Why it is separate.** This used to be the body of NetVueHost.Run,
/// written against Kestrel's routing and Photino's window. Nothing in it
/// needs either: it takes a request and produces a response. Pulled out, the
/// same logic answers a Kestrel request (NetVue.Host), a Tauri custom-protocol
/// request (NetVue.Host.Tauri, in-process, NativeAOT) or a unit test, and each
/// transport is reduced to translating its own request and response types.
///
/// **Lifecycle.** Construct, map the app's routes (via
/// <see cref="NetVueEngineOptions.ConfigureRoutes"/>), <see cref="Start"/> —
/// which returns at once and composes plugins on a background thread while
/// the shell's startup overlay polls /startup-status — then
/// <see cref="StopAsync"/> when the window closes.
/// </summary>
public sealed class NetVueEngine
{
    private static readonly string[] PluginApiVerbs = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE"];

    private readonly NetVueEngineOptions _options;
    private readonly NetVueRouter _appRoutes = new();
    private readonly NetVueRouter _builtInRoutes = new();
    private readonly ServiceCollection _services = new();
    private readonly BackgroundServiceHost _backgroundServices = new();

    // Populated by composition on a background thread while requests are
    // already being answered — hence concurrent collections and a volatile
    // snapshot, the same shapes NetVueHost.Run used for the same reason.
    private readonly ConcurrentDictionary<string, IAppModule> _apiModules = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IAppModule> _settingsModules = new();
    private readonly List<PluginActivationDescriptor> _installed = [];
    private volatile IReadOnlyDictionary<string, PluginActivationStatus> _activation =
        new Dictionary<string, PluginActivationStatus>();
    private volatile byte[]? _manifestJson;

    private readonly TaskCompletionSource _launchRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _composition = Task.CompletedTask;

    public NetVueEngine(NetVueEngineOptions options)
    {
        _options = options;
        WebRoot = options.ResolveWebRoot();

        _backgroundServices.ServiceFailed += (name, error) =>
            Console.Error.WriteLine($"[service {name}] {error.Message}");

        // The app's ConfigureServices registers first, so anything a plugin's
        // later adds can depend on the app's own singletons — see
        // SwappableServiceProvider for why this is not just one container.
        options.ConfigureServices?.Invoke(_services);
        Services = new SwappableServiceProvider(_services.BuildServiceProvider());

        MapBuiltInRoutes();
        options.ConfigureRoutes?.Invoke(_appRoutes, Services);
    }

    public NetVueEngineOptions Options => _options;

    /// <summary>The app's services, then the app's plus every plugin's once composition is done.</summary>
    public SwappableServiceProvider Services { get; }

    public StartupProgress Progress { get; } = new();

    /// <summary>Where the shell's static files are served from.</summary>
    public string WebRoot { get; }

    /// <summary>Completes once every plugin is composed and the manifest exists.</summary>
    public Task Composition => _composition;

    /// <summary>Window.json from the content root, then <see cref="NetVueEngineOptions.ConfigureWindow"/>.</summary>
    public WindowSpec LoadWindowSpec()
    {
        var spec = WindowConfigLoader.Load(_options.ContentRoot);
        _options.ConfigureWindow?.Invoke(spec);
        return spec;
    }

    /// <summary>
    /// Starts the app's background services and plugin composition, and
    /// returns at once. Call after the transport is ready to answer
    /// /startup-status, so the overlay can watch composition happen.
    /// </summary>
    public void Start()
    {
        // Before composition, not after: the app's own services depend only on
        // the app's container, which already exists. See NetVueHost's history.
        _backgroundServices.StartAll(_options.BackgroundServices);

        _composition = Task.Run(_options.TwoPhaseStartup ? ComposeInTwoPhasesAsync : ComposeAsync);
    }

    /// <summary>Cancels every background service, waiting a bounded moment for them.</summary>
    public Task StopAsync() => _backgroundServices.StopAllAsync();

    /// <summary>
    /// Answers <paramref name="request"/>, or returns null when no route
    /// matches — the transport then tries its static files.
    ///
    /// Order: the app's own routes, the built-in ones, then the plugin API.
    /// </summary>
    public Task<NetVueResponse?> HandleAsync(NetVueRequest request)
    {
        if (_appRoutes.TryGet(request, out var appHandler))
        {
            return Wrap(appHandler(request));
        }

        if (_builtInRoutes.TryGet(request, out var builtInHandler))
        {
            return Wrap(builtInHandler(request));
        }

        if (request.Path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            && PluginApiVerbs.Contains(request.Method))
        {
            return Wrap(DispatchToPluginAsync(request));
        }

        return Task.FromResult<NetVueResponse?>(null);

        static async Task<NetVueResponse?> Wrap(Task<NetVueResponse> response) => await response.ConfigureAwait(false);
    }

    // ----------------------------------------------------------------- routes

    private void MapBuiltInRoutes()
    {
        var routes = _builtInRoutes;

        // Polled by the shell's startup overlay while composition runs.
        routes.Map("GET", "/startup-status", _ => Task.FromResult(NetVueResponse.Json(Progress.Snapshot())));

        // Served from memory: the folder the app runs from may be read-only.
        routes.Map("GET", "/manifest.json", _ => Task.FromResult(
            _manifestJson is { } manifest ? new NetVueResponse { Body = manifest } : NetVueResponse.NotFound()));

        // What the settings screen reads to draw each plugin's switch. Served
        // for disabled plugins too — that screen is how one is switched back on.
        routes.Map("GET", "/plugin-activation", _ => Task.FromResult(NetVueResponse.Json(
            _activation.Values
                .OrderBy(a => a.Plugin, StringComparer.Ordinal)
                .Select(a => new PluginActivationReport(a.Plugin, a.State.ToString(), a.CanBeDisabled, a.BlockedBy))
                .ToArray())));

        // The dry run: what a switch would take with it, before confirming.
        routes.Map("GET", "/plugin-activation/impact", request =>
        {
            if (!request.Query.TryGetValue("plugin", out var plugin)
                || !request.Query.TryGetValue("enable", out var enableText)
                || !bool.TryParse(enableText, out var enable))
            {
                return Task.FromResult(NetVueResponse.Problem("'plugin' and 'enable' are required.", 400));
            }

            return Task.FromResult(NetVueResponse.Json(
                PluginActivation.PreviewChange(_installed, ReadActivationSettings(), plugin, enable)));
        });

        // Writes ONE key — the operator's decision. Dependents follow by
        // derivation, never by writing their keys too (see PluginActivation).
        routes.Map("POST", "/plugin-activation", request =>
        {
            if (_options.ActivationStore is null)
            {
                return Task.FromResult(NetVueResponse.Problem("No activation store is configured.", 501));
            }

            var change = EngineJson.Deserialize(request.BodyUtf8, NetVueJsonContext.Default.PluginActivationChange);
            if (change is null || string.IsNullOrEmpty(change.Plugin))
            {
                return Task.FromResult(NetVueResponse.Problem("A body { plugin, enable } is required.", 400));
            }

            var impact = PluginActivation.PreviewChange(_installed, ReadActivationSettings(), change.Plugin, change.Enable);
            if (!impact.Allowed)
            {
                return Task.FromResult(NetVueResponse.Problem(
                    $"'{change.Plugin}' cannot be switched {(change.Enable ? "on" : "off")}.", 409));
            }

            _options.ActivationStore.Write(PluginActivation.SettingKey(change.Plugin), change.Enable ? "1" : "0");
            _activation = PluginActivation.Resolve(_installed, ReadActivationSettings());

            // The shell must reload: plugin bundles are imported once and Vue
            // cannot un-register a card. Said plainly rather than pretended.
            return Task.FromResult(NetVueResponse.Json(new ActivationChangeResult(true, true, impact)));
        });

        routes.Map("GET", "/background-services", _ => Task.FromResult(NetVueResponse.Json(
            _backgroundServices.GetStatus().Select(BackgroundServiceReport.From).ToArray())));

        // Every plugin probed in parallel, each failure contained: one plugin
        // that hangs or throws must not hide the state of all the others.
        routes.Map("GET", "/plugin-health", async _ =>
        {
            var probes = _apiModules.Values.Select(async module =>
            {
                try
                {
                    var health = await module.CheckHealthAsync().ConfigureAwait(false);
                    return new PluginHealthReport(module.Name, health.State.ToString(), health.Reason, health.IsUsable);
                }
                catch (Exception e)
                {
                    // Unknown, not Unavailable: our failure to ask is not the
                    // plugin's failure to work.
                    return new PluginHealthReport(module.Name, nameof(PluginHealthState.Unknown), e.Message, true);
                }
            });

            var reports = await Task.WhenAll(probes).ConfigureAwait(false);
            return NetVueResponse.Json(reports.OrderBy(r => r.Plugin, StringComparer.Ordinal).ToArray());
        });

        routes.Map("GET", "/plugin-settings", _ => Task.FromResult(NetVueResponse.Json(
            new PluginSettingsManifest([.. _settingsModules
                .Select(entry => new PluginSettingsGroup(entry.Key, DescribeSettings(entry.Value)))
                .Where(group => group.Sections.Count > 0)
                .OrderBy(group => group.Plugin, StringComparer.Ordinal)]))));

        if (_options.TwoPhaseStartup)
        {
            // Idempotent: a retry or a double-click must not matter.
            routes.Map("POST", "/launch", _ =>
            {
                _launchRequested.TrySetResult();
                return Task.FromResult(NetVueResponse.Accepted());
            });
        }
    }

    private async Task<NetVueResponse> DispatchToPluginAsync(NetVueRequest request)
    {
        // "/api/{plugin}/{*subPath}"
        var rest = request.Path.AsSpan("/api/".Length);
        var slash = rest.IndexOf('/');
        var plugin = Uri.UnescapeDataString((slash < 0 ? rest : rest[..slash]).ToString());
        var subPath = slash < 0 ? "" : Uri.UnescapeDataString(rest[(slash + 1)..].ToString());

        if (plugin.Length == 0 || !_apiModules.TryGetValue(plugin, out var module))
        {
            return NetVueResponse.NotFound();
        }

        var result = await module.HandleApiRequestAsync(new PluginApiRequest
        {
            Method = request.Method,
            SubPath = subPath,
            Query = request.Query,
            BodyUtf8 = request.Method is "GET" or "HEAD" ? ReadOnlyMemory<byte>.Empty : request.BodyUtf8,
        }).ConfigureAwait(false);

        return result is null ? NetVueResponse.NotFound() : NetVueResponse.Json(result);
    }

    // ------------------------------------------------------------ composition

    private IReadOnlyDictionary<string, string> ReadActivationSettings()
    {
        try
        {
            return _options.ActivationStore?.Read() ?? EmptySettings;
        }
        catch (Exception e)
        {
            // A store that throws must neither stop startup nor disable everything.
            Console.Error.WriteLine($"[activation] Lecture des réglages impossible : {e.Message}");
            return EmptySettings;
        }
    }

    private static readonly IReadOnlyDictionary<string, string> EmptySettings = new Dictionary<string, string>();

    private IReadOnlyList<DiscoveredPlugin> Discover() => _options.PluginSource switch
    {
        NetVuePluginSource.Static => PluginLoader.DiscoverStatic(
            _options.StaticPlugins ?? StaticPluginCatalog.Registrations, Path.Combine(WebRoot, "plugins"), Progress),
        _ => PluginLoader.Discover(_options.PluginsRoot ?? PluginPathResolver.Resolve(), Progress),
    };

    /// <summary>
    /// Single phase: discover, initialise, publish — one uninterrupted pass.
    /// </summary>
    private async Task ComposeAsync()
    {
        try
        {
            var discovered = Discover();
            var loaded = await PluginLoader.InitializeAsync(
                discovered, Progress, Services, ReadActivationSettings).ConfigureAwait(false);

            // Activation resolved once, for the whole set — the cascade needs
            // every plugin's RequiredPlugins before deciding about any of them.
            lock (_installed)
            {
                _installed.AddRange(loaded.Select(p => new PluginActivationDescriptor(
                    p.Module.Name, p.Module.RequiredPlugins, p.Module.EnabledByDefault, p.Module.CanBeDisabled)));
            }

            _activation = PluginActivation.Resolve(_installed, ReadActivationSettings());

            PublishPlugins(loaded);
            Progress.Report("Composing services");
            Services.Swap(_services.BuildServiceProvider());
            WriteManifest();
            Progress.Complete();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[netvue] Plugin composition failed: {e}");
            Progress.Complete("Startup failed");
        }
    }

    /// <summary>
    /// <see cref="NetVueEngineOptions.TwoPhaseStartup"/>: discovery alone, a
    /// wait for POST /launch, then everything else — so an operator can adjust
    /// plugins on a pre-launch screen before any plugin's InitializeAsync runs.
    /// </summary>
    private async Task ComposeInTwoPhasesAsync()
    {
        try
        {
            var discovered = Discover();
            lock (_installed)
            {
                _installed.AddRange(PluginLoader.DescribeActivation(discovered));
            }

            _activation = PluginActivation.Resolve(_installed, ReadActivationSettings());
            foreach (var plugin in discovered)
            {
                _settingsModules[plugin.Module.Name] = plugin.Module;
            }

            Progress.MarkAwaitingLaunch();
            await _launchRequested.Task.ConfigureAwait(false);
            Progress.BeginLaunch();

            var loaded = await PluginLoader.InitializeAsync(
                discovered, Progress, Services, ReadActivationSettings).ConfigureAwait(false);

            // Re-read: a switch may have flipped on the pre-launch screen.
            _activation = PluginActivation.Resolve(_installed, ReadActivationSettings());

            PublishPlugins(loaded);

            // The app's own data-touching registrations, deferred until launch,
            // after every plugin's ConfigureServices.
            _options.ConfigureServicesOnLaunch?.Invoke(_services);

            Progress.Report("Composing services");
            Services.Swap(_services.BuildServiceProvider());

            if (_options.BackgroundServicesOnLaunch is { } factory)
            {
                foreach (var service in factory(Services))
                {
                    if (!_backgroundServices.Start(service))
                    {
                        Progress.Report($"service '{service.Name}' déjà démarré");
                    }
                }
            }

            WriteManifest();
            Progress.Complete();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[netvue] Plugin composition failed: {e}");
            Progress.Complete("Startup failed");
        }
    }

    private readonly List<PluginManifestEntry> _manifestEntries = [];

    /// <summary>
    /// For each loaded plugin: register its services, expose it if active,
    /// start its background services, and make its bundle reachable under
    /// /plugins/{folder}/ — copied there for a folder plugin, already there for
    /// a static one.
    /// </summary>
    private void PublishPlugins(IReadOnlyList<LoadedPlugin> loaded)
    {
        var publishedRoot = Path.Combine(WebRoot, "plugins");
        var copyBundles = _options.PluginSource == NetVuePluginSource.Folder;
        if (copyBundles && Directory.Exists(publishedRoot))
        {
            // Nothing from a previous run may linger: a removed plugin's bundle
            // would otherwise still be served.
            Directory.Delete(publishedRoot, recursive: true);
        }

        foreach (var plugin in loaded)
        {
            // One plugin failing here — a ConfigureServices that throws, a
            // missing dependency assembly surfacing on first use — must cost
            // that plugin only. Before, the exception escaped to the
            // composition's catch-all and the app came up with NO plugins at
            // all, which is the opposite of how discovery already treats a
            // broken plugin (skipped, reported, never fatal).
            try
            {
                PublishPlugin(plugin, publishedRoot, copyBundles);
            }
            catch (Exception e)
            {
                _apiModules.TryRemove(plugin.FolderName, out _);
                _settingsModules.TryRemove(plugin.Module.Name, out _);
                Console.Error.WriteLine($"[netvue] Plugin '{plugin.FolderName}' failed to compose and was skipped: {e}");
                Progress.Report($"{plugin.FolderName}: échec, ignoré");
            }
        }
    }

    private void PublishPlugin(LoadedPlugin plugin, string publishedRoot, bool copyBundles)
    {
        var active = _activation.GetValueOrDefault(plugin.Module.Name)?.IsEnabled ?? true;

        // Runs regardless: a disabled plugin's services may still be what a
        // sibling compiles against. Staged first and only added once the
        // whole call succeeded, so a plugin throwing half-way leaves none
        // of its registrations behind for the others to trip over.
        var staged = new ServiceCollection();
        plugin.Module.ConfigureServices(staged);
        foreach (var descriptor in staged)
        {
            ((IServiceCollection)_services).Add(descriptor);
        }

        _settingsModules[plugin.Module.Name] = plugin.Module;

        if (!active)
        {
            Progress.Report($"{plugin.FolderName}: désactivé");
            return;
        }

        _apiModules[plugin.FolderName] = plugin.Module;

        foreach (var service in plugin.Module.GetBackgroundServices())
        {
            if (!_backgroundServices.Start(service))
            {
                Progress.Report($"{plugin.FolderName}: service '{service.Name}' déjà démarré");
            }
        }

        // A backend-only plugin (no ClientEntryScript) has no bundle to
        // publish and nothing to say about it.
        if (string.IsNullOrEmpty(plugin.Module.ClientEntryScript))
        {
            return;
        }

        if (!Directory.Exists(plugin.ClientDistPath))
        {
            Console.WriteLine($"Plugin '{plugin.Module.Name}' has no built client bundle at " +
                $"'{plugin.ClientDistPath}' — run its client's `npm run build` first. Skipping.");
            return;
        }

        var publishDir = Path.Combine(publishedRoot, plugin.FolderName);
        if (copyBundles)
        {
            CopyDirectory(plugin.ClientDistPath, publishDir);
        }

        // Vite's library build names extracted CSS "style.css" — loaded
        // separately from the JS (see PluginManifestEntry.StyleSheet).
        var styleSheetUrl = File.Exists(Path.Combine(plugin.ClientDistPath, "style.css"))
            ? $"/plugins/{plugin.FolderName}/style.css"
            : null;

        _manifestEntries.Add(new PluginManifestEntry(
            plugin.Module.Name,
            $"/plugins/{plugin.FolderName}/{plugin.Module.ClientEntryScript}",
            plugin.Module.GetRoutes(),
            styleSheetUrl));
    }

    private void WriteManifest()
    {
        var json = EngineJson.Serialize(new PluginManifest([.. _manifestEntries]));
        if (_options.WriteManifestFile)
        {
            Directory.CreateDirectory(WebRoot);
            File.WriteAllBytes(Path.Combine(WebRoot, "manifest.json"), json);
        }

        _manifestJson = json;
    }

    /// <summary>
    /// A plugin's settings sections, or none if asking it threw — one plugin
    /// having a bad day must not blank the whole settings screen.
    /// </summary>
    public static IReadOnlyList<PluginSettingsSection> DescribeSettings(IAppModule module)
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
