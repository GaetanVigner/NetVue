using System.Runtime.Loader;

namespace NetVue.Core;

/// <summary>
/// The host's grip on one plugin's isolated load context — what lets a hot
/// reload actually release a plugin's assemblies rather than leaving every
/// previous generation loaded until the process exits.
///
/// Exposed as an opaque handle rather than the <see cref="AssemblyLoadContext"/>
/// itself: the only legitimate operation outside the loader is
/// <see cref="Unload"/>, and handing the context out invites code to hold a
/// reference to it, which is precisely what prevents collection.
/// </summary>
public sealed class PluginHandle
{
    private readonly WeakReference<AssemblyLoadContext> _context;
    private AssemblyLoadContext? _strong;

    internal PluginHandle(AssemblyLoadContext context)
    {
        _strong = context;
        _context = new WeakReference<AssemblyLoadContext>(context);
    }

    /// <summary>
    /// Begins unloading the plugin's assemblies. The runtime completes it once
    /// nothing references them any more — which is why the host disposes the
    /// module, empties the registries and the event bus, and rebuilds the
    /// service container BEFORE calling this: each of those holds references
    /// that would otherwise pin the context forever.
    ///
    /// Idempotent. Safe to call on a plugin whose load failed (nothing to do).
    /// </summary>
    public void Unload()
    {
        var context = Interlocked.Exchange(ref _strong, null);
        context?.Unload();
    }

    /// <summary>
    /// A weak reference to the context, for a test that wants to observe
    /// collection after <see cref="Unload"/>. Not for production code: the
    /// whole point of the handle is not to hand the context out.
    /// </summary>
    public WeakReference ContextForTests() =>
        _context.TryGetTarget(out var context) ? new WeakReference(context) : new WeakReference(null);
}

/// <summary>A successfully loaded plugin: its C# module instance plus where its built Vue bundle lives on disk.</summary>
/// <param name="Handle">The load context, for the host to unload on reload. Null only for a module not loaded through <see cref="PluginLoader"/> (tests).</param>
/// <param name="InProcess">
/// A compile-time module (<c>NetVueHostOptions.Modules</c>): same contract,
/// same lifecycle, no load context and no client bundle of its own — its
/// screens are compiled into the shell.
/// </param>
public sealed record LoadedPlugin(string FolderName, IAppModule Module, string ClientDistPath, PluginHandle? Handle = null, bool InProcess = false);

/// <summary>
/// A plugin whose module has been instantiated but not yet initialised —
/// the result of <see cref="PluginLoader.Discover"/>. Everything on
/// <see cref="Module"/> that is a plain property (Name, RequiredPlugins,
/// EnabledByDefault, CanBeDisabled, GetSettingsSections()) is safe to read
/// off this; anything that touches the outside world (InitializeAsync) has
/// deliberately not run yet.
/// </summary>
/// <param name="Handle">The load context, for the host to unload on reload.</param>
public sealed record DiscoveredPlugin(string FolderName, string PluginDir, IAppModule Module, PluginHandle? Handle = null, bool InProcess = false);

/// <summary>
/// Scans a plugins directory and loads every subfolder that looks like a plugin.
/// Expected layout per plugin, matching what the netvue-plugin template produces:
///   plugins/&lt;FolderName&gt;/bin/&lt;FolderName&gt;.dll
///   plugins/&lt;FolderName&gt;/client/dist/...
/// No manifest or registration file is required — dropping a built plugin folder
/// in is enough. Each attempt is also a lightweight integrity check: a plugin
/// whose assembly fails to load, that has no IAppModule implementation, or
/// whose InitializeAsync() throws, is skipped (logged, and reported via
/// progress if provided) rather than crashing the host.
///
/// **Two stages, exposed separately.** <see cref="Discover"/> (assembly
/// loading, instantiation — no plugin code runs beyond the constructor) and
/// <see cref="InitializeAsync"/> (dependency ordering, then each active
/// plugin's own InitializeAsync — where a plugin registers into a shared
/// registry, opens a connection, starts touching the outside world). The
/// split lets the host read every plugin's settings schema and activation
/// switch off the discovered set before deciding what to initialise, and lets
/// a test observe one without the other. <see cref="LoadAllAsync"/> composes
/// both back to back, which is what the host does on every composition.
/// </summary>
public static class PluginLoader
{
    private static readonly IReadOnlyDictionary<string, string> EmptySettings = new Dictionary<string, string>();

    /// <summary>
    /// PASS 1 alone: finds every plugin folder, loads its assembly, and
    /// instantiates its <see cref="IAppModule"/> — nothing more. No plugin
    /// code runs beyond its own constructor; UseServices and InitializeAsync
    /// are both still ahead, in <see cref="InitializeAsync"/>.
    ///
    /// Dependencies (<see cref="IAppModule.RequiredPlugins"/>) are NOT
    /// resolved or ordered here — that needs every module's Name, which is
    /// exactly what this pass exists to discover; ordering is
    /// <see cref="InitializeAsync"/>'s job, once every candidate is known.
    /// </summary>
    public static IReadOnlyList<DiscoveredPlugin> Discover(string pluginsRoot, StartupProgress? progress = null)
    {
        var discovered = new List<DiscoveredPlugin>();
        if (!Directory.Exists(pluginsRoot))
        {
            return discovered;
        }

        var pluginDirs = Directory.EnumerateDirectories(pluginsRoot).ToList();
        progress?.SetTotal(pluginDirs.Count + 1);

        foreach (var pluginDir in pluginDirs)
        {
            var folderName = Path.GetFileName(pluginDir);
            var (module, handle, failureReason) = TryInstantiateModule(pluginDir);

            if (module is null)
            {
                progress?.Report(failureReason is null
                    ? $"{folderName}: skipped"
                    : $"{folderName}: {failureReason}");
                continue;
            }

            discovered.Add(new DiscoveredPlugin(folderName, pluginDir, module, handle));
        }

        return discovered;
    }

    /// <summary>
    /// Every discovered plugin's activation descriptor — the plain-property
    /// read <see cref="PluginActivation.Resolve"/> needs, available straight
    /// off <see cref="Discover"/>'s result with no plugin code run beyond
    /// what already happened to produce it.
    /// </summary>
    public static IReadOnlyList<PluginActivationDescriptor> DescribeActivation(
        IReadOnlyList<DiscoveredPlugin> discovered) =>
        [.. discovered.Select(d => new PluginActivationDescriptor(
            d.Module.Name, d.Module.RequiredPlugins, d.Module.EnabledByDefault, d.Module.CanBeDisabled))];

    /// <param name="discovered">The result of a prior <see cref="Discover"/> call.</param>
    /// <param name="progress">Optional startup-overlay reporter.</param>
    /// <param name="services">
    /// Handed to each module via <see cref="IAppModule.UseServices"/> before
    /// its InitializeAsync — how a plugin resolves host services. Pass the
    /// host's swappable provider, not a snapshot: plugins loaded later in this
    /// same pass haven't registered theirs yet.
    /// </param>
    /// <param name="readActivationSettings">
    /// Read once, before initialising anything, to decide WHICH plugins get
    /// <see cref="IAppModule.InitializeAsync"/> called at all.
    ///
    /// **The bug this closes.** InitializeAsync is where a plugin registers
    /// into a shared registry — a payment provider, a printer, a loyalty
    /// integration — or otherwise starts touching the outside world. It used
    /// to run for every discovered plugin unconditionally, with activation
    /// checked only afterwards, downstream, to decide whether to expose the
    /// plugin's routes and UI. That gated visibility, not existence: a card
    /// payment provider an operator had switched OFF still registered itself
    /// and could still be chosen to handle a real transaction — reporting
    /// success to the kiosk while no money changed hands anywhere. A
    /// disabled plugin must not exist for anything downstream to pick, not
    /// merely stay unlisted.
    ///
    /// Null means "no activation store wired up" — every plugin behaves as
    /// if fully enabled by its own default, matching the framework's
    /// existing behaviour for an application that never wired up
    /// <c>NetVueHostOptions.ActivationStore</c> at all.
    /// </param>
    /// <param name="initializeNone">
    /// True to treat every plugin as switched off for this pass, whatever the
    /// settings say — the host's safe mode. The plugins are still returned
    /// (settings and activation stay editable, which is the point of safe
    /// mode), none runs any code beyond <see cref="IAppModule.UseServices"/>.
    /// </param>
    public static async Task<IReadOnlyList<LoadedPlugin>> InitializeAsync(
        IReadOnlyList<DiscoveredPlugin> discovered, StartupProgress? progress = null, IServiceProvider? services = null,
        Func<IReadOnlyDictionary<string, string>>? readActivationSettings = null,
        bool initializeNone = false)
    {
        var loaded = new List<LoadedPlugin>();
        var candidates = discovered.ToList();

        // Resolved from every DISCOVERED candidate, before any of them is
        // initialised. Name/RequiredPlugins/EnabledByDefault/CanBeDisabled are
        // plain properties on the module Discover already created — none of
        // them need InitializeAsync to have run, which is exactly what makes
        // it possible to decide activation before touching the outside world.
        var descriptors = DescribeActivation(discovered);
        var activation = PluginActivation.Resolve(descriptors, readActivationSettings?.Invoke() ?? EmptySettings);

        // A plugin whose InitializeAsync threw is not "present" for its
        // children: a child that initialises against a parent that never
        // finished setting up half-works in ways nobody can diagnose from the
        // settings screen. Tracked here, consulted below.
        var present = candidates.Select(c => c.Module.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in OrderByDependency(candidates))
        {
            var (folderName, pluginDir, module, handle, inProcess) = candidate;

            var missing = module.RequiredPlugins.Where(r => !present.Contains(r)).ToList();
            if (missing.Count > 0)
            {
                // Skipped, never fatal: these appliances are updated remotely,
                // and a partial deployment must not leave one unable to start.
                // A kiosk missing a payment method can still be repaired from
                // its own management screen; one that refuses to boot needs
                // someone on site.
                progress?.Report($"{folderName}: requires {string.Join(", ", missing)}, not installed");
                continue;
            }

            var blockedBy = module.RequiredPlugins.Where(failed.Contains).ToList();
            if (blockedBy.Count > 0)
            {
                progress?.Report($"{folderName}: requires {string.Join(", ", blockedBy)}, which failed to initialize");
                failed.Add(module.Name);
                continue;
            }

            // Before InitializeAsync, so a plugin that needs a host service
            // to decide *whether* to register itself has it available there.
            // Unconditional even when off: UseServices only stores a
            // reference on real plugins (see e.g. PaymentTerminal's), and a
            // disabled plugin switched back on later must not need a restart
            // to have one.
            if (services is not null)
            {
                module.UseServices(services);
            }

            var active = !initializeNone && (activation.GetValueOrDefault(module.Name)?.IsEnabled ?? true);
            if (!active)
            {
                // Not initialised — see readActivationSettings's doc comment
                // for why this is a correctness fix, not just tidiness. Still
                // added to `loaded` below: its own settings must stay
                // editable, and switching it back on later needs it tracked
                // without a rescan.
                progress?.Report(initializeNone ? $"{folderName}: mode sans échec" : $"{folderName}: désactivé");
                loaded.Add(new LoadedPlugin(folderName, module, inProcess ? "" : Path.Combine(pluginDir, "client", "dist"), handle, inProcess));
                continue;
            }

            try
            {
                await module.InitializeAsync();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"'{module.Name}'.InitializeAsync() threw: {ex.Message}");
                progress?.Report($"{folderName}: failed to initialize");
                failed.Add(module.Name);
                continue;
            }

            progress?.Report($"Loaded {module.Name}");
            loaded.Add(new LoadedPlugin(folderName, module, inProcess ? "" : Path.Combine(pluginDir, "client", "dist"), handle, inProcess));
        }

        return loaded;
    }

    /// <summary>
    /// <see cref="Discover"/> followed immediately by <see cref="InitializeAsync"/>
    /// — one composition pass, as the host runs it at boot and on every reload.
    /// </summary>
    public static Task<IReadOnlyList<LoadedPlugin>> LoadAllAsync(
        string pluginsRoot, StartupProgress? progress = null, IServiceProvider? services = null,
        Func<IReadOnlyDictionary<string, string>>? readActivationSettings = null,
        bool initializeNone = false, IReadOnlyList<IAppModule>? inProcess = null) =>
        InitializeAsync([.. InProcess(inProcess ?? []), .. Discover(pluginsRoot, progress)], progress, services, readActivationSettings, initializeNone);

    /// <summary>
    /// Compile-time modules as candidates for the same pipeline as the
    /// plugins found on disk: dependency order, activation, UseServices,
    /// InitializeAsync. The folder name is the module's name — it is the key
    /// of its <c>/api/&lt;Name&gt;/…</c> dispatch, as for a plugin.
    /// </summary>
    public static IReadOnlyList<DiscoveredPlugin> InProcess(IReadOnlyList<IAppModule> modules) =>
        modules.Select(m => new DiscoveredPlugin(m.Name, "", m, null, InProcess: true)).ToList();

    /// <summary>
    /// Releases what a module holds, if it says it holds anything:
    /// <see cref="IAsyncDisposable"/> first, else <see cref="IDisposable"/>,
    /// else nothing. A disposer that throws is reported through the return
    /// value rather than propagated — the host is in the middle of tearing a
    /// whole composition down and one plugin's failure to let go must not
    /// stop the others from being disposed.
    /// </summary>
    /// <returns>Null when disposal succeeded or was not needed; the exception otherwise.</returns>
    public static async Task<Exception?> DisposeModuleAsync(IAppModule module)
    {
        try
        {
            switch (module)
            {
                case IAsyncDisposable asyncDisposable:
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }

            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    /// <summary>
    /// Parents before children, so a child can rely on whatever its parent
    /// registered during InitializeAsync.
    ///
    /// A depth-first walk rather than a strict topological sort, because it has
    /// to survive input a sort would choke on: a cycle (A needs B, B needs A),
    /// and a requirement naming a plugin that is not installed. Both are
    /// tolerated here by emitting the plugin anyway — the missing-requirement
    /// check in the caller decides whether it actually runs, and a cycle
    /// degrades to an arbitrary but stable order rather than an exception
    /// during startup.
    /// </summary>
    internal static List<DiscoveredPlugin> OrderByDependency(List<DiscoveredPlugin> candidates)
    {
        var byName = new Dictionary<string, DiscoveredPlugin>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            byName.TryAdd(candidate.Module.Name, candidate);
        }

        var ordered = new List<DiscoveredPlugin>(candidates.Count);
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(DiscoveredPlugin candidate)
        {
            var name = candidate.Module.Name;
            // `visiting` is the cycle guard: without it A -> B -> A recurses
            // until the stack runs out, and a crash at startup is a far worse
            // outcome than an unspecified order.
            if (!emitted.Add(name) || !visiting.Add(name))
            {
                return;
            }

            foreach (var required in candidate.Module.RequiredPlugins)
            {
                if (byName.TryGetValue(required, out var parent))
                {
                    Visit(parent);
                }
            }

            visiting.Remove(name);
            ordered.Add(candidate);
        }

        foreach (var candidate in candidates)
        {
            Visit(candidate);
        }

        return ordered;
    }

    /// <summary>
    /// Loads and instantiates a plugin's module WITHOUT initialising it.
    ///
    /// The split matters: dependency ordering has to know every module's Name
    /// before it can honour RequiredPlugins, and a name is only knowable once
    /// the assembly is loaded. Initialising here would run children before
    /// their parents whenever the filesystem happened to list them first.
    /// </summary>
    private static (IAppModule? Module, PluginHandle? Handle, string? FailureReason) TryInstantiateModule(string pluginDir)
    {
        var binDir = Path.Combine(pluginDir, "bin");
        if (!Directory.Exists(binDir))
        {
            return (null, null, "no build output (bin/) yet");
        }

        var folderName = Path.GetFileName(pluginDir);
        var assemblyPath = Path.Combine(binDir, $"{folderName}.dll");
        if (!File.Exists(assemblyPath))
        {
            // Falls back to a single-dll heuristic in case AssemblyName doesn't
            // match the plugin's folder name.
            assemblyPath = Directory.EnumerateFiles(binDir, "*.dll").FirstOrDefault();
        }

        if (assemblyPath is null || !File.Exists(assemblyPath))
        {
            return (null, null, "no plugin assembly found in bin/");
        }

        PluginLoadContext? context = null;
        try
        {
            context = new PluginLoadContext(assemblyPath);
            var assembly = context.LoadFromAssemblyPath(assemblyPath);

            var moduleType = GetLoadableTypes(assembly)
                .FirstOrDefault(t => typeof(IAppModule).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface);

            if (moduleType is null)
            {
                context.Unload();
                return (null, null, "no IAppModule implementation found");
            }

            if (Activator.CreateInstance(moduleType) is not IAppModule created)
            {
                context.Unload();
                return (null, null, $"{moduleType.Name} could not be instantiated");
            }

            return (created, new PluginHandle(context), null);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to load plugin from '{assemblyPath}': {ex.Message}");
            context?.Unload();
            return (null, null, "failed to load");
        }
    }

    private static IEnumerable<Type> GetLoadableTypes(System.Reflection.Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (System.Reflection.ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }
}
