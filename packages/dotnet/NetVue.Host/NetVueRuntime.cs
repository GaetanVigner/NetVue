using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;

namespace NetVue.Host;

/// <summary>
/// Everything that lives between the HTTP server and the plugins: the
/// composition engine, run once at boot and again on every reload, plus the
/// lifecycle state the endpoints and the shell observe.
///
/// <see cref="NetVueHost"/> owns one of these per process. It is the same
/// object whether the process opened a window (<see cref="NetVueHost.Run"/>)
/// or not (<see cref="NetVueHost.StartHeadlessAsync"/>), which is what makes
/// the whole startup/reload sequence testable without Photino.
/// </summary>
internal sealed class NetVueRuntime : IAppLifecycle, IAsyncDisposable
{
    private static readonly IReadOnlyDictionary<string, string> EmptySettings = new Dictionary<string, string>();

    private readonly NetVueHostOptions _options;
    private readonly JsonSerializerOptions _json;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _pluginsRoot;
    private readonly string _webRoot;

    // Replaced on every composition; read by endpoints on every request.
    // Volatile so a request thread sees the swap as one atomic step.
    private volatile Composition? _current;
    private volatile Task? _reloadInProgress;
    private volatile LifecycleState _state = LifecycleState.Booting;
    private IDisposable? _bridge;

    public NetVueRuntime(NetVueHostOptions options, JsonSerializerOptions json)
    {
        _options = options;
        _json = json;
        Progress = new StartupProgress();
        Events = new ServerEvents(json);
        // Starts empty: an endpoint that resolves before the first composition
        // finishes gets "no such service", not a null reference. The shell's
        // startup overlay keeps real calls away until Done anyway.
        Services = new SwappableServiceProvider(new ServiceCollection().BuildServiceProvider());
        _pluginsRoot = options.PluginsRoot ?? PluginPathResolver.Resolve();
        _webRoot = options.WebRoot ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
        SafeModeRequested = options.SafeMode ?? SafeModeFromEnvironment(options.Args);
        SubscribeBridge();
    }

    public StartupProgress Progress { get; }

    public ServerEvents Events { get; }

    /// <summary>Always the CURRENT composition's container — see <see cref="SwappableServiceProvider"/>.</summary>
    public SwappableServiceProvider Services { get; }

    /// <summary>What the first boot was asked to do. The state itself says what actually happened.</summary>
    public bool SafeModeRequested { get; }

    // ---- IAppLifecycle ----------------------------------------------------

    public LifecycleState State => _state;

    public int Generation { get; private set; }

    public DateTimeOffset? LastReloadAt { get; private set; }

    public string? LastReloadReason { get; private set; }

    public event Action<LifecycleState>? StateChanged;

    public LifecycleReport Report() => new(_state.ToString(), Generation, LastReloadAt, LastReloadReason);

    // ---- What the endpoints read ------------------------------------------

    public IReadOnlyDictionary<string, IAppModule> ApiModules => _current?.ApiModules ?? Empty;

    public IReadOnlyDictionary<string, IAppModule> SettingsModules => _current?.SettingsModules ?? Empty;

    public IReadOnlyList<PluginActivationDescriptor> Installed => _current?.Installed ?? [];

    /// <summary>True when the module is on in the current composition (or unknown to it: a name that is not installed is not a switched-off one).</summary>
    public bool IsActive(string moduleName) =>
        !Activation.TryGetValue(moduleName, out var status) || status.IsEnabled;

    public IReadOnlyDictionary<string, PluginActivationStatus> Activation
    {
        get => _current?.Activation ?? EmptyActivation;
        set
        {
            if (_current is { } current)
            {
                current.Activation = value;
            }
        }
    }

    public IReadOnlyList<BackgroundServiceStatus> BackgroundStatus => _current?.Background.GetStatus() ?? [];

    private static readonly IReadOnlyDictionary<string, IAppModule> Empty = new Dictionary<string, IAppModule>();
    private static readonly IReadOnlyDictionary<string, PluginActivationStatus> EmptyActivation = new Dictionary<string, PluginActivationStatus>();

    public IReadOnlyDictionary<string, string> ReadActivationSettings()
    {
        try
        {
            return _options.ActivationStore?.Read() ?? EmptySettings;
        }
        catch (Exception e)
        {
            // A settings store that throws must not take startup down, and
            // must not silently disable everything either.
            Console.Error.WriteLine($"[activation] Lecture des réglages impossible : {e.Message}");
            return EmptySettings;
        }
    }

    // ---- Boot / reload / shutdown -------------------------------------------

    /// <summary>The first composition. Runs on a background thread while the window is already open.</summary>
    public async Task BootAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await ComposeWithFallbackAsync(SafeModeRequested).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReloadResult> ReloadAsync(string reason, CancellationToken cancellationToken = default)
    {
        if (_state == LifecycleState.Booting)
        {
            return ReloadResult.Denied("The application is still starting.");
        }

        var veto = _options.ReloadGuard?.Invoke();
        if (veto is not null)
        {
            return ReloadResult.Denied(veto);
        }

        // Join a reload already under way rather than queue a second one: two
        // "Apply" presses a second apart want one new composition, not two.
        if (_reloadInProgress is { } inProgress)
        {
            await inProgress.WaitAsync(cancellationToken).ConfigureAwait(false);
            return ReloadResult.Ok;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_reloadInProgress is { } raced)
            {
                await raced.WaitAsync(cancellationToken).ConfigureAwait(false);
                return ReloadResult.Ok;
            }

            var work = DoReloadAsync(reason);
            _reloadInProgress = work;
            try
            {
                await work.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _reloadInProgress = null;
            }

            return ReloadResult.Ok;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DoReloadAsync(string reason)
    {
        LastReloadReason = reason;
        LastReloadAt = DateTimeOffset.UtcNow;

        // Order matters, and each step is placed for a reason:
        // 1. Progress is reset BEFORE the client is told, so the page the
        //    shell reloads into never sees the previous composition's Done.
        // 2. The client is told BEFORE teardown, while the bus still carries
        //    the bridge that forwards the event to it.
        Progress.Reset("Rechargement…");
        SetState(LifecycleState.Reloading);
        await AppEventBus.Instance.PublishAsync(LifecycleEvents.Reloading, Report()).ConfigureAwait(false);

        await TeardownAsync().ConfigureAwait(false);
        await ComposeWithFallbackAsync(safeMode: false).ConfigureAwait(false);

        await AppEventBus.Instance.PublishAsync(LifecycleEvents.Reloaded, Report()).ConfigureAwait(false);
    }

    /// <summary>Tears the current composition down. Idempotent. Called by Run when the window closes.</summary>
    public async Task ShutdownAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await TeardownAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync().ConfigureAwait(false);
        _bridge?.Dispose();
        _gate.Dispose();
    }

    // ---- The two halves -------------------------------------------------------

    /// <summary>
    /// Composes normally; if that throws, composes again in safe mode so the
    /// operator gets a screen to fix things from. A second failure is let
    /// through: at that point the application's own composition root is
    /// broken, and no screen can hide it.
    /// </summary>
    private async Task ComposeWithFallbackAsync(bool safeMode)
    {
        try
        {
            await ComposeAsync(safeMode).ConfigureAwait(false);
            SetState(safeMode ? LifecycleState.SafeMode : LifecycleState.Running);
        }
        catch (Exception e) when (!safeMode)
        {
            Console.Error.WriteLine($"[lifecycle] La composition a échoué ({e.GetType().Name}: {e.Message}) — passage en mode sans échec.");
            LastReloadReason = $"Composition failed: {e.Message}";
            await TeardownAsync().ConfigureAwait(false);
            await ComposeAsync(safeMode: true).ConfigureAwait(false);
            SetState(LifecycleState.SafeMode);
        }
    }

    /// <summary>
    /// One composition: the app's services, every plugin, the manifest. The
    /// same sequence at boot and on reload.
    /// </summary>
    private async Task ComposeAsync(bool safeMode)
    {
        var composition = new Composition();

        // One shared IServiceCollection for the whole composition: the app's
        // own ConfigureServices registers first, so anything a plugin's
        // ConfigureServices later adds can depend on the app's services.
        var services = new ServiceCollection();
        services.AddSingleton<IAppLifecycle>(this);
        services.AddSingleton(Progress);
        services.AddSingleton(Events);
        _options.ConfigureServices?.Invoke(services);

        // An early container, so a plugin that resolves a host service during
        // InitializeAsync (through the swappable provider it received) finds
        // the app's registrations. Replaced below once every plugin has added
        // its own.
        SwapServices(services.BuildServiceProvider());

        var publishedPluginsDir = Path.Combine(_webRoot, "plugins");
        if (Directory.Exists(publishedPluginsDir))
        {
            // Clear out anything published by a previous composition so
            // removed/renamed plugins don't linger.
            Directory.Delete(publishedPluginsDir, recursive: true);
        }

        var loaded = await PluginLoader.LoadAllAsync(
            _pluginsRoot, Progress, Services, ReadActivationSettings, initializeNone: safeMode, inProcess: _options.Modules).ConfigureAwait(false);
        composition.Plugins.AddRange(loaded);

        // Activation is resolved ONCE, here, for the whole set — the cascade
        // needs every plugin's RequiredPlugins before it can decide about any
        // of them. Then it gates EXPOSURE: a plugin that is off is simply
        // absent from the manifest, so its bundle is never imported and its
        // cards never exist.
        composition.Installed.AddRange(loaded.Select(p => new PluginActivationDescriptor(
            p.Module.Name, p.Module.RequiredPlugins, p.Module.EnabledByDefault, p.Module.CanBeDisabled)));
        composition.Activation = PluginActivation.Resolve(composition.Installed, ReadActivationSettings());

        var manifestEntries = new List<PluginManifestEntry>();
        var pluginServices = new List<IBackgroundService>();

        foreach (var plugin in loaded)
        {
            var active = !safeMode && (composition.Activation.GetValueOrDefault(plugin.Module.Name)?.IsEnabled ?? true);

            // Its own activation switch stays editable even when it is off —
            // otherwise switching a plugin back on would mean editing the
            // settings file by hand.
            composition.SettingsModules[plugin.Module.Name] = plugin.Module;

            if (!active)
            {
                continue;
            }

            // Only an ACTIVE plugin contributes services, routes and loops. A
            // disabled plugin must not be reachable in any way — see
            // PluginLoader.InitializeAsync's readActivationSettings for the
            // bug that taught this.
            plugin.Module.ConfigureServices(services);
            composition.ApiModules[plugin.FolderName] = plugin.Module;
            pluginServices.AddRange(plugin.Module.GetBackgroundServices());

            if (plugin.InProcess)
            {
                // Compiled into the host: its screens are in the shell's own
                // bundle, nothing to publish, nothing in the manifest.
                continue;
            }

            if (string.IsNullOrEmpty(plugin.Module.ClientEntryScript))
            {
                // A plugin without a screen (a driver, a provider, a worker)
                // says so with an empty entry script: nothing to publish,
                // nothing to warn about.
                continue;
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

        // The final container: the app's services plus every active plugin's.
        Progress.Report("Composing services");
        var provider = services.BuildServiceProvider();
        SwapServices(provider);
        composition.Provider = provider;

        // Background work starts from the FINAL container, after every plugin
        // has initialised — a loop that resolves a plugin-provided service
        // must find it there.
        composition.Background.ServiceFailed += (name, error) =>
            Console.Error.WriteLine($"[service {name}] {error.Message}");
        composition.Background.StartAll(_options.BackgroundServices);
        if (_options.BackgroundServicesFactory is { } factory)
        {
            composition.Background.StartAll(factory(Services));
        }

        foreach (var service in pluginServices)
        {
            if (!composition.Background.Start(service))
            {
                Progress.Report($"service '{service.Name}' déjà démarré");
            }
        }

        var manifest = new PluginManifest(manifestEntries);
        Directory.CreateDirectory(_webRoot);
        File.WriteAllText(Path.Combine(_webRoot, "manifest.json"), JsonSerializer.Serialize(manifest, _json));

        // Published before Complete: an endpoint answering the shell's first
        // real request must already see this composition.
        _current = composition;
        Generation++;

        // Only after this point are manifest.json AND the container guaranteed
        // to reflect every plugin above — that's why the Vue shell waits for
        // Done before fetching the manifest or making any real API call.
        Progress.Complete(safeMode ? "Mode sans échec" : "Ready");
    }

    /// <summary>
    /// Releases everything the current composition holds, in the order that
    /// lets the plugins' assemblies actually be collected afterwards: stop the
    /// loops that run plugin code, let each module release its resources,
    /// drop every reference the shared singletons hold (registries, bus),
    /// drop the container, and only then unload the load contexts.
    /// </summary>
    private async Task TeardownAsync()
    {
        var composition = Interlocked.Exchange(ref _current, null);
        if (composition is null)
        {
            return;
        }

        await composition.Background.StopAllAsync().ConfigureAwait(false);

        foreach (var plugin in composition.Plugins)
        {
            var error = await PluginLoader.DisposeModuleAsync(plugin.Module).ConfigureAwait(false);
            if (error is not null)
            {
                Console.Error.WriteLine($"[lifecycle] '{plugin.Module.Name}' failed to dispose: {error.Message}");
            }
        }

        // The bus carries this runtime's own bridge to the client; Clear drops
        // it with everything else, so it is put back at once.
        AppEventBus.Instance.Clear();
        SubscribeBridge();
        ProviderRegistries.ResetAll();

        // An empty provider, not the disposed one: an app endpoint that
        // resolves during the gap gets "no such service" rather than
        // ObjectDisposedException.
        SwapServices(new ServiceCollection().BuildServiceProvider());

        foreach (var plugin in composition.Plugins)
        {
            plugin.Handle?.Unload();
        }
    }

    private void SwapServices(ServiceProvider next)
    {
        var previous = Services.Swap(next);
        if (previous is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private void SubscribeBridge()
    {
        _bridge?.Dispose();
        _bridge = AppEventBus.Instance.SubscribeAll((appEvent, _) =>
        {
            var forward = appEvent.Name.StartsWith("lifecycle.", StringComparison.OrdinalIgnoreCase)
                || (_options.ForwardEventToClient?.Invoke(appEvent) ?? true);
            if (forward)
            {
                Events.Publish(appEvent.Name, appEvent.Payload, appEvent.OccurredAt);
            }

            return Task.CompletedTask;
        });
    }

    private void SetState(LifecycleState state)
    {
        if (_state == state)
        {
            return;
        }

        _state = state;
        try
        {
            StateChanged?.Invoke(state);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[lifecycle] A StateChanged handler threw: {e.Message}");
        }

        // Fire-and-forget on purpose: state changes happen inside the gate,
        // and a subscriber that awaited something slow would hold every
        // reload behind it.
        _ = AppEventBus.Instance.PublishAsync(LifecycleEvents.StateChanged, Report());
    }

    private static bool SafeModeFromEnvironment(string[] args)
    {
        if (args.Any(a => a.Equals("--safe-mode", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var env = Environment.GetEnvironmentVariable("NETVUE_SAFE_MODE");
        return env is "1" or "true" or "True";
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

    /// <summary>Everything one composition built, so the next teardown knows what to release.</summary>
    private sealed class Composition
    {
        public ServiceProvider? Provider;
        public readonly List<LoadedPlugin> Plugins = [];
        public readonly List<PluginActivationDescriptor> Installed = [];
        public readonly ConcurrentDictionary<string, IAppModule> ApiModules = new();
        public readonly ConcurrentDictionary<string, IAppModule> SettingsModules = new();
        public readonly BackgroundServiceHost Background = new();
        public volatile IReadOnlyDictionary<string, PluginActivationStatus> Activation = EmptyActivation;
    }
}
